using ControleFinanceiro.Application.FinanceAI.Agente;
using ControleFinanceiro.Application.Financeiro.Orcamentos;
using ControleFinanceiro.Contracts.Financeiro.Orcamentos;
using ControleFinanceiro.SharedKernel.Abstractions;

namespace ControleFinanceiro.Application.FinanceAI.Tools;

/// <summary>
/// Mesma consulta da tela Orçamento (GET /orcamentos): <see cref="OrcamentoAppService.ObterPorCompetenciaAsync"/>.
/// O realizado segue a regra da tela (data de vencimento, rateio, categoria pai soma as filhas, sem a conta
/// consolidada da fatura).
/// </summary>
public sealed class BuscarMetasOrcamentoTool(OrcamentoAppService orcamentos, IClock clock) : IFinanceTool
{
    public string Name => "buscar_metas_orcamento";
    public string Description => "Orçamento da competência, igual à tela Orçamento: metas por categoria (pai soma as filhas), realizado (por data de VENCIMENTO, mesma base do resultado do mês, soma dos rateios, sem a conta consolidada da fatura), percentual consumido e estouros.";
    public string InputSchema => """
        {
          "type": "object",
          "properties": {
            "competencia": { "type": "string", "description": "Competência no formato yyyy-MM (ex: 2026-10). Se omitida, usa o mês atual." },
            "apenasComMeta": { "type": "boolean", "description": "Se true, lista só as categorias com meta cadastrada (padrão true). A tela mostra todas." }
          }
        }
        """;

    public async Task<string> ExecuteAsync(string inputJson, ToolContext context, CancellationToken cancellationToken)
    {
        var hoje = DataReferencia.Hoje(clock);
        var args = ArgumentosFerramenta.De(inputJson, hoje);
        var competencia = args.Texto("competencia") ?? hoje.ToString("yyyy-MM");
        if (!DateOnly.TryParseExact(competencia, "yyyy-MM", out _))
            return AgenteJson.Serializar(new { erro = "Competência inválida. Use o formato yyyy-MM." });
        var apenasComMeta = args.Booleano("apenasComMeta") ?? true;

        var resposta = await orcamentos.ObterPorCompetenciaAsync(new OrcamentoQueryRequest { Competencia = competencia }, cancellationToken);
        var itens = resposta.Itens.Where(i => !apenasComMeta || i.ValorMeta.HasValue)
            .OrderByDescending(i => i.PercentualConsumido ?? 0m)
            .Select(i => new
            {
                id = i.MetaId,
                contaGerencialId = i.ContaGerencialId,
                contaPaiId = i.ContaPaiId,
                codigo = i.ContaGerencialCodigo,
                categoria = i.ContaGerencialDescricao,
                valorMeta = i.ValorMeta,
                gastoReal = i.ValorRealizado,
                saldoRestante = i.ValorMeta - i.ValorRealizado,
                percentualUtilizado = i.PercentualConsumido,
                estourou = i.Estourado
            })
            .ToList();

        return AgenteJson.Serializar(new
        {
            competencia = resposta.Competencia,
            totalMetas = resposta.Itens.Count(i => i.ValorMeta.HasValue),
            totalOrcado = resposta.TotalMeta,
            totalGasto = resposta.TotalRealizado,
            percentualConsumido = resposta.PercentualConsumido,
            possuiEstouro = resposta.PossuiEstouro,
            baseDeData = "vencimento",
            metas = itens,
            mensagem = itens.Count == 0 ? "Nenhuma meta cadastrada para esta competência." : null
        });
    }
}
