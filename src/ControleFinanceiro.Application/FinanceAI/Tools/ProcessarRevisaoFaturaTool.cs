using System.Text.Json;
using System.Text.Json.Nodes;
using ControleFinanceiro.Application.Common.Exceptions;
using ControleFinanceiro.Application.Conciliacao;
using ControleFinanceiro.Application.FinanceAI.Agente;
using ControleFinanceiro.Contracts.Conciliacao;

namespace ControleFinanceiro.Application.FinanceAI.Tools;

/// <summary>
/// Confirma a revisão de uma fatura pela MESMA operação da tela (<see cref="RevisaoFaturaAppService"/>,
/// <c>POST /faturas/{faturaId}/conciliacoes/{id}/revisao</c>): mesmo corpo de itens, mesmo aceite de
/// leitura parcial, mesmos blocos e o mesmo resultado por item. A primeira chamada roda a operação real em
/// simulação (rollback) e devolve a prévia por item; só a chamada confirmada grava.
/// </summary>
public sealed class ProcessarRevisaoFaturaTool(RevisaoFaturaAppService revisao) : IFinanceTool, IFerramentaComSimulacaoPrevia
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public string Name => "processar_revisao_fatura";
    public string Description => "Confirma vários itens da revisão (conciliação) de uma fatura numa operação só, a mesma do botão Confirmar da tela: cada item é vinculado a um lançamento existente, vira lançamento novo ou é ignorado. A primeira chamada devolve a prévia por item (quantos serão processados e o motivo de cada falha) sem gravar; mostre ao usuário antes de confirmar. Leitura parcial (soma dos itens diferente do total do documento) só é confirmada com aceitarLeituraParcial=true, depois de o usuário aceitar. O corpo de cada item é o mesmo da API (itemId, acao e os dados de vincular ou criar, com IDs).";
    public string InputSchema => """
        {
          "type": "object",
          "properties": {
            "faturaId": { "type": "string", "description": "ID da fatura (GUID)" },
            "conciliacaoId": { "type": "string", "description": "ID da revisão/conciliação (GUID)" },
            "aceitarLeituraParcial": { "type": "boolean", "description": "Aceite explícito da leitura parcial, só depois de o usuário concordar. Padrão false." },
            "itens": {
              "type": "array",
              "description": "Itens a processar, no mesmo formato da API.",
              "items": {
                "type": "object",
                "properties": {
                  "itemId": { "type": "string", "description": "ID do item pendente" },
                  "acao": { "type": "string", "enum": ["vincular", "criar", "ignorar"] },
                  "vincular": { "type": "object", "description": "Para acao=vincular: { contaPagarId, valorEsperadoSistema, usarValorFatura, aceitarParcelaDivergente?, aprender?, camposParaAprender?, reembolso? } (IDs)." },
                  "criar": { "type": "object", "description": "Para acao=criar: { descricao, recebedorId, pagadorId?, formaPagamentoId, rateios: [{ contaGerencialId, valor }], recorrencia?, reembolso?, observacao?, aprender?, camposParaAprender?, pagadoresAdicionaisIds?, valoresPorPagador?, modoDivisao? } (IDs)." }
                },
                "required": ["itemId", "acao"]
              }
            }
          },
          "required": ["faturaId", "conciliacaoId", "itens"]
        }
        """;

    public async Task<string> ExecuteAsync(string inputJson, ToolContext context, CancellationToken cancellationToken)
    {
        var input = JsonNode.Parse(inputJson)?.AsObject();
        if (!Guid.TryParse(input?["faturaId"]?.GetValue<string>(), out var faturaId))
            return RespostaFerramenta.NaoEncontrado("faturaId", "faturaId inválido.");
        if (!Guid.TryParse(input?["conciliacaoId"]?.GetValue<string>(), out var conciliacaoId))
            return RespostaFerramenta.NaoEncontrado("conciliacaoId", "conciliacaoId inválido.");

        ProcessarRevisaoFaturaRequest? request;
        try
        {
            request = input!.Deserialize<ProcessarRevisaoFaturaRequest>(Json);
        }
        catch (JsonException ex)
        {
            return ErroFerramenta.Criar(CodigoErroFerramenta.EntradaInvalida, $"Itens em formato inválido: {ex.Message}");
        }

        try
        {
            var resultado = await revisao.ProcessarAsync(faturaId, conciliacaoId, request!, cancellationToken);
            if (resultado is null)
                return RespostaFerramenta.NaoEncontrado("conciliacaoId", "Revisão não encontrada nesta fatura.");

            var mensagem = $"{resultado.Concluidos} de {resultado.Total} item(ns) processados; {resultado.Falhas} com erro."
                + (resultado.RevisaoConcluida ? " A revisão da fatura foi concluída." : "");
            return RespostaFerramenta.Sucesso(mensagem, new
            {
                previaConfirmacao = $"{resultado.Concluidos} de {resultado.Total} item(ns) serão processados; {resultado.Falhas} com problema"
                    + string.Concat(resultado.Resultados.Where(r => !r.Ok).Take(10).Select(r => $" | {r.ItemId}: {r.Erro}")),
                total = resultado.Total,
                concluidos = resultado.Concluidos,
                falhas = resultado.Falhas,
                revisaoConcluida = resultado.RevisaoConcluida,
                resultados = resultado.Resultados.Select(r => new { itemId = r.ItemId, ok = r.Ok, erro = r.Erro })
            });
        }
        catch (ApplicationValidationException ex)
        {
            return ErroFerramenta.Criar(CodigoErroFerramenta.Validacao, string.Join(" ", ex.Errors.SelectMany(e => e.Value)));
        }
    }
}
