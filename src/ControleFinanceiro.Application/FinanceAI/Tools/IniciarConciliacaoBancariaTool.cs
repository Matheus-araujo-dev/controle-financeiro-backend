using System.Text.Json;
using System.Text.Json.Nodes;
using ControleFinanceiro.Application.Cadastros.ContasBancarias;
using ControleFinanceiro.Contracts.Cadastros.ContasBancarias;
using ControleFinanceiro.Contracts.Common;
using ControleFinanceiro.Application.Conciliacao;

using ControleFinanceiro.Application.FinanceAI.Agente;

namespace ControleFinanceiro.Application.FinanceAI.Tools;

public sealed class IniciarConciliacaoBancariaTool(ContaBancariaAppService contasBancarias, ConciliacaoAppService conciliacao) : IFinanceTool
{
    public string Name => "iniciar_conciliacao_bancaria";
    public string Description => "Inicia conciliação bancária a partir de arquivo OFX ou CSV anexado ao chat ou enviado em arquivoBase64, como na tela. Faz parse do extrato, identifica movimentações e encontra correspondências inteligentes com lançamentos existentes.";
    public string InputSchema => """
        {
          "type": "object",
          "properties": {
            "contaBancariaId":   { "type": "string", "description": "ID da conta bancária (GUID). Se informado, usa diretamente." },
            "contaBancariaNome": { "type": "string", "description": "Nome da conta bancária (busca parcial). Usado quando o ID não é conhecido." },
        """ + ArquivoBase64Agente.SchemaArquivo + """
          },
          "required": []
        }
        """;

    public async Task<string> ExecuteAsync(string inputJson, ToolContext context, CancellationToken cancellationToken)
    {
        var input = JsonNode.Parse(inputJson);
        var contaIdStr = input?["contaBancariaId"]?.GetValue<string>();
        var contaNome = input?["contaBancariaNome"]?.GetValue<string>();

        var (arquivoBase64, erroArquivo) = ArquivoBase64Agente.Ler(input, "extrato.ofx");
        if (erroArquivo is not null)
            return JsonSerializer.Serialize(new { erro = erroArquivo });
        using var arquivoTemporario = arquivoBase64;

        var caminhoArquivo = arquivoTemporario?.Caminho ?? context.ArquivoAnexoPath;
        if (string.IsNullOrWhiteSpace(caminhoArquivo))
            return JsonSerializer.Serialize(new { erro = "Nenhum arquivo foi anexado. Peça ao usuário para enviar o arquivo OFX ou CSV do extrato bancário ou informe arquivoBase64 + nomeArquivo." });

        if (!File.Exists(caminhoArquivo))
            return JsonSerializer.Serialize(new { erro = "Arquivo anexado não encontrado no servidor." });

        Guid? contaBancariaId = null;
        if (!string.IsNullOrWhiteSpace(contaIdStr) && Guid.TryParse(contaIdStr, out var cid))
            contaBancariaId = cid;

        if (contaBancariaId is null)
        {
            if (string.IsNullOrWhiteSpace(contaNome))
                return JsonSerializer.Serialize(new { erro = "Informe contaBancariaId ou contaBancariaNome para identificar a conta." });

            // Mesma listagem de contas ativas da tela (ContaBancariaAppService).
            var contas = (await contasBancarias.ListarAsync(
                    new ContaBancariaListQueryRequest { Ativo = true, PageSize = PageRequest.MaxPageSize }, cancellationToken))
                .Items;

            var conta = contas.FirstOrDefault(c => c.Nome.Contains(contaNome, StringComparison.OrdinalIgnoreCase))
                ?? contas.FirstOrDefault(c => contaNome.Contains(c.Nome, StringComparison.OrdinalIgnoreCase));

            if (conta is null)
            {
                var disponiveis = contas.Select(c => $"{c.Nome} ({c.Banco})").ToList();
                return JsonSerializer.Serialize(new { erro = $"Conta bancária '{contaNome}' não encontrada.", contasDisponiveis = disponiveis });
            }

            contaBancariaId = conta.Id;
        }

        var fileName = arquivoTemporario?.Nome ?? context.ArquivoAnexoNome ?? "extrato.ofx";
        try
        {
            await using var stream = new FileStream(caminhoArquivo, FileMode.Open, FileAccess.Read);
            var resultado = await conciliacao.IniciarAsync(contaBancariaId.Value, fileName, stream, cancellationToken);

            if (resultado is null)
                return JsonSerializer.Serialize(new { erro = "Conta bancária não encontrada." });

            var pendentes = resultado.Itens.Where(i => i.Status == "Pendente").ToArray();
            var conciliados = resultado.Itens.Where(i => i.Status == "Conciliado").ToArray();
            var ignorados = resultado.Itens.Where(i => i.Status == "Ignorado").ToArray();
            var comSugestao = pendentes.Count(i => i.SugestaoMovimentacaoId.HasValue);

            return JsonSerializer.Serialize(new
            {
                conciliacaoId = resultado.Id,
                contaBancariaId = resultado.ContaBancariaId,
                arquivo = resultado.NomeArquivo,
                formato = resultado.Formato,
                periodo = $"{resultado.DataInicio:yyyy-MM-dd} a {resultado.DataFim:yyyy-MM-dd}",
                resumo = new
                {
                    totalItens = resultado.Itens.Count,
                    pendentes = pendentes.Length,
                    conciliados = conciliados.Length,
                    ignorados = ignorados.Length,
                    comSugestao,
                    valorTotalPendente = pendentes.Sum(i => i.Valor),
                    valorTotalConciliado = conciliados.Sum(i => i.Valor),
                    linhasIgnoradas = resultado.LinhasIgnoradas
                },
                instrucao = pendentes.Length > 0
                    ? $"Há {pendentes.Length} itens pendentes ({comSugestao} com sugestão de match). Use buscar_conciliacoes_bancarias com o conciliacaoId para ver os detalhes, e gerenciar_item_conciliacao_bancaria para conciliar ou ignorar cada item."
                    : "Todos os itens já foram processados."
            });
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or FormatException or InvalidDataException)
        {
            // CC-03: classifica pelo tipo da exceção, não pelo texto da mensagem.
            return ErroFerramenta.Criar(CodigoErroFerramenta.RegraNegocio, ex.Message,
                proximoPasso: "Explique o problema ao usuário e ajuste os dados com ele antes de tentar de novo.");
        }
    }
}
