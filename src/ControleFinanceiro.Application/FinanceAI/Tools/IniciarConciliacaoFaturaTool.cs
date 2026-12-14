using System.Text.Json;
using System.Text.Json.Nodes;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.Conciliacao;
using Microsoft.EntityFrameworkCore;

using ControleFinanceiro.Application.FinanceAI.Agente;

namespace ControleFinanceiro.Application.FinanceAI.Tools;

public sealed class IniciarConciliacaoFaturaTool(IAppDbContext db, ImportacaoFaturaAgenteAppService importacao) : IFinanceTool
{
    public string Name => "iniciar_conciliacao_fatura";
    public string Description => "Inicia a revisão (conciliação) de uma fatura de cartão a partir do arquivo anexado (PDF, CSV ou OFX). O cartão e a fatura são detectados pelo arquivo; informe cartaoNome ou faturaId só se a detecção pedir. Lê o arquivo, identifica itens e encontra correspondências inteligentes com lançamentos já existentes (fuzzy matching por valor, data e nome). Retorna preview com itens pendentes, candidatos e sugestões aprendidas.";
    public string InputSchema => """
        {
          "type": "object",
          "properties": {
            "cartaoNome": { "type": "string", "description": "Nome do cartão (ex: 'Mercado Pago', 'Nubank'). Busca parcial." },
            "faturaId": { "type": "string", "description": "ID da fatura (GUID). Opcional: sem ele a fatura é encontrada (ou criada) pelo vencimento do arquivo." }
          },
          "required": []
        }
        """;

    public async Task<string> ExecuteAsync(string inputJson, ToolContext context, CancellationToken cancellationToken)
    {
        var input = JsonNode.Parse(inputJson);
        var cartaoNome = input?["cartaoNome"]?.GetValue<string>();
        var faturaIdStr = input?["faturaId"]?.GetValue<string>();

        if (string.IsNullOrWhiteSpace(context.ArquivoAnexoPath))
            return JsonSerializer.Serialize(new { erro = "Nenhum arquivo foi anexado. Peça ao usuário para enviar o arquivo da fatura (PDF, CSV ou OFX)." });

        if (!File.Exists(context.ArquivoAnexoPath))
            return JsonSerializer.Serialize(new { erro = "Arquivo anexado não encontrado no servidor." });

        Guid? faturaId = null;
        if (!string.IsNullOrWhiteSpace(faturaIdStr) && Guid.TryParse(faturaIdStr, out var fid))
            faturaId = fid;

        Guid? cartaoId = null;
        if (faturaId is null && !string.IsNullOrWhiteSpace(cartaoNome))
        {
            var cartoes = await db.Cartoes.AsNoTracking()
                .Where(c => c.Ativo)
                .Select(c => new { c.Id, c.Nome, c.Bandeira, c.NumeroFinal })
                .ToListAsync(cancellationToken);

            var cartao = cartoes.FirstOrDefault(c => c.Nome.Contains(cartaoNome, StringComparison.OrdinalIgnoreCase))
                ?? cartoes.FirstOrDefault(c => cartaoNome.Contains(c.Nome, StringComparison.OrdinalIgnoreCase));

            if (cartao is null)
            {
                var disponiveis = cartoes.Select(c => $"{c.Nome} ({c.Bandeira} ****{c.NumeroFinal})").ToList();
                return JsonSerializer.Serialize(new { erro = $"Cartão '{cartaoNome}' não encontrado.", cartoesDisponiveis = disponiveis });
            }

            cartaoId = cartao.Id;
        }

        var fileName = context.ArquivoAnexoNome ?? "fatura.pdf";
        try
        {
            var aberta = await importacao.AbrirArquivoAsync(context.ArquivoAnexoPath, fileName, cartaoId, faturaId, cancellationToken);
            if (aberta.Abertura.Ambiguidade is { } ambiguidade)
            {
                return JsonSerializer.Serialize(new
                {
                    erro = ambiguidade.Mensagem + " Pergunte ao usuário e chame de novo com cartaoNome.",
                    cartoesDisponiveis = ambiguidade.Cartoes.Select(c => $"{c.Nome} ({c.Bandeira} ****{c.NumeroFinal})").ToArray()
                });
            }

            var resultado = aberta.Sessao;
            if (resultado is null)
                return JsonSerializer.Serialize(new { erro = "Fatura não encontrada." });

            var pendentes = resultado.Itens.Where(i => i.Status == "Pendente").ToArray();
            var conciliados = resultado.Itens.Where(i => i.Status == "Conciliado").ToArray();
            var ignorados = resultado.Itens.Where(i => i.Status == "Ignorado").ToArray();
            var comCorrespondenciaClara = pendentes.Count(i => i.Candidatos.Any(c => c.CorrespondenciaClara));

            return JsonSerializer.Serialize(new
            {
                conciliacaoId = resultado.Id,
                faturaId = resultado.FaturaId,
                arquivo = resultado.NomeArquivo,
                cartao = aberta.Abertura.Cartao?.Nome,
                vencimento = aberta.Abertura.Vencimento?.ToString("dd/MM/yyyy"),
                faturaCriada = aberta.Abertura.FaturaCriada,
                avisoLeitura = resultado.AvisoLeitura,
                avisos = aberta.Abertura.Avisos,
                totalDocumento = resultado.TotalDocumento,
                leituraParcial = resultado.LeituraParcial,
                diferencaLeitura = resultado.DiferencaLeitura,
                resumo = new
                {
                    totalItens = resultado.Itens.Count,
                    pendentes = pendentes.Length,
                    conciliados = conciliados.Length,
                    ignorados = ignorados.Length,
                    comCorrespondenciaClara,
                    valorTotalPendente = pendentes.Sum(i => i.Valor),
                    valorTotalConciliado = conciliados.Sum(i => i.Valor)
                },
                instrucao = pendentes.Length > 0
                    ? $"Há {pendentes.Length} itens pendentes ({comCorrespondenciaClara} com correspondência clara). Use listar_itens_pendentes_conciliacao para ver os detalhes e conciliar item a item, ou direcione o usuário para a tela de revisão da fatura."
                    : "Todos os itens já foram processados."
            });
        }
        catch (ControleFinanceiro.Application.Common.Exceptions.PdfProtegidoPorSenhaException)
        {
            return JsonSerializer.Serialize(new { erro = "O PDF está protegido por senha. Peça ao usuário para enviar o arquivo pela tela de importação de fatura, que pede a senha." });
        }
        catch (ControleFinanceiro.Application.Common.Exceptions.ApplicationValidationException ex)
        {
            return JsonSerializer.Serialize(new { erro = string.Join(" ", ex.Errors.SelectMany(e => e.Value)) });
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or FormatException or InvalidDataException)
        {
            // CC-03: classifica pelo tipo da exceção, não pelo texto da mensagem.
            return ErroFerramenta.Criar(CodigoErroFerramenta.RegraNegocio, ex.Message,
                proximoPasso: "Explique o problema ao usuário e ajuste os dados com ele antes de tentar de novo.");
        }
    }
}
