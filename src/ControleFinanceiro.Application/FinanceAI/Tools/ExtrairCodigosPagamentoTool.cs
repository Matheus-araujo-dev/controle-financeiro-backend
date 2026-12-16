using System.Text.Json;
using System.Text.Json.Nodes;
using ControleFinanceiro.Application.FinanceAI.Agente;
using ControleFinanceiro.Application.Financeiro.CodigosPagamento;
using ControleFinanceiro.Contracts.Financeiro.Common;

namespace ControleFinanceiro.Application.FinanceAI.Tools;

/// <summary>
/// Mesma extração do botão "Ler de PDF/imagem" do campo de código de pagamento da tela
/// (POST /codigos-pagamento/extrair → <see cref="CodigoPagamentoExtracaoService.Extrair"/>):
/// procura linhas digitáveis e Pix copia-e-cola no texto de um PDF e/ou analisa textos já lidos
/// (ex.: conteúdo de QR Codes). Não grava nada.
/// </summary>
public sealed class ExtrairCodigosPagamentoTool(CodigoPagamentoExtracaoService extracao) : IFinanceTool
{
    public string Name => "extrair_codigos_pagamento";

    public string Description =>
        "Lê códigos de pagamento (boleto, convênio, Pix copia-e-cola) de um PDF anexado ao chat ou enviado em arquivoBase64, " +
        "e/ou de textos já lidos do arquivo (ex.: conteúdo de um QR Code), como o botão \"Ler de PDF/imagem\" da tela. " +
        "Devolve os candidatos (código, tipo, valor, vencimento, recebedor, página). Não grava nada: para usar um código, " +
        "envie-o em codigoPagamento ao criar ou alterar a conta a pagar.";

    public string InputSchema => """
        {
          "type": "object",
          "properties": {
            "textos": { "type": "array", "items": { "type": "string" }, "description": "Textos lidos do arquivo (ex.: QR Codes decodificados). Até 20." },
        """ + ArquivoBase64Agente.SchemaArquivo + """
          },
          "required": []
        }
        """;

    public async Task<string> ExecuteAsync(string inputJson, ToolContext context, CancellationToken cancellationToken)
    {
        var input = JsonNode.Parse(inputJson);
        var textos = input?["textos"] is JsonArray lista
            ? lista.Select(t => t is JsonValue v && v.TryGetValue<string>(out var s) ? s : null)
                .Where(t => !string.IsNullOrWhiteSpace(t)).Select(t => t!).ToArray()
            : [];

        var (arquivoBase64, erroArquivo) = ArquivoBase64Agente.Ler(input, "documento.pdf");
        if (erroArquivo is not null)
            return JsonSerializer.Serialize(new { erro = erroArquivo });
        using var arquivoTemporario = arquivoBase64;

        var caminho = arquivoTemporario?.Caminho ?? context.ArquivoAnexoPath;
        var nome = arquivoTemporario?.Nome ?? context.ArquivoAnexoNome;
        if (string.IsNullOrWhiteSpace(caminho) || !File.Exists(caminho))
        {
            caminho = null;
            nome = null;
        }
        long? tamanho = caminho is null ? null : new FileInfo(caminho).Length;
        if (CodigoPagamentoExtracaoService.ValidarEntrada(nome, null, tamanho, textos) is { } erro)
            return ErroFerramenta.Criar(CodigoErroFerramenta.RegraNegocio, erro,
                proximoPasso: "Peça o PDF do boleto/cobrança, ou leia o QR Code e envie o conteúdo em textos.");

        try
        {
            ExtrairCodigosPagamentoResponse resultado;
            if (caminho is null)
                resultado = extracao.Extrair(null, textos);
            else
            {
                await using var stream = new FileStream(caminho, FileMode.Open, FileAccess.Read);
                using var memoria = new MemoryStream();
                await stream.CopyToAsync(memoria, cancellationToken);
                memoria.Position = 0;
                resultado = extracao.Extrair(memoria, textos);
            }

            return JsonSerializer.Serialize(new
            {
                total = resultado.Candidatos.Count,
                candidatos = resultado.Candidatos.Select(c => new
                {
                    codigo = c.Codigo,
                    tipo = c.Tipo,
                    tipoDescricao = c.TipoDescricao,
                    valor = c.Valor,
                    vencimento = c.Vencimento?.ToString("yyyy-MM-dd"),
                    nomeRecebedor = c.NomeRecebedor,
                    fonte = c.Fonte,
                    pagina = c.Pagina
                }),
                avisos = resultado.Avisos,
                mensagem = resultado.Candidatos.Count == 0 ? "Nenhum código de pagamento encontrado." : null
            });
        }
        catch (ControleFinanceiro.Application.Common.Exceptions.ApplicationValidationException ex)
        {
            return ErroFerramenta.Criar(CodigoErroFerramenta.RegraNegocio, ex.Message,
                proximoPasso: "Explique o problema ao usuário.");
        }
    }
}
