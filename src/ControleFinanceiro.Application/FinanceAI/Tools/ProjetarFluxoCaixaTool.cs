using System.Text.Json.Nodes;
using ControleFinanceiro.Application.Dashboard;
using ControleFinanceiro.Application.FinanceAI.Agente;
using ControleFinanceiro.Contracts.Dashboard;
using ControleFinanceiro.SharedKernel.Abstractions;

namespace ControleFinanceiro.Application.FinanceAI.Tools;

/// <summary>
/// Projeção "a partir de hoje": a mesma implementação do fluxo de caixa da tela
/// (/dashboard/fluxo-caixa?dataInicial=hoje&amp;dias=N, visão Caixa), sem consulta própria.
/// </summary>
public sealed class ProjetarFluxoCaixaTool(IDashboardFluxoCaixaService fluxoCaixa, IClock clock) : IFinanceTool
{
    public string Name => "projetar_fluxo_caixa";
    public string Description => "Projeta o fluxo de caixa diário a partir de hoje pelos próximos N dias, com a mesma regra do fluxo de caixa do dashboard (/dashboard/fluxo-caixa com dataInicial=hoje): saldo realizado até ontem, contas em aberto por vencimento, movimentações, recorrências e compras importadas. Identifica dias com risco de saldo negativo.";
    public string InputSchema => """
        {
          "type": "object",
          "properties": {
            "dias": { "type": "integer", "description": "Quantidade de dias para projetar (padrão 30, 1 a 90)" },
            "contaBancariaIds": { "type": "array", "items": { "type": "string" }, "description": "Contas bancárias consideradas (vazio = todas), igual ao filtro do dashboard" }
          }
        }
        """;

    public async Task<string> ExecuteAsync(string inputJson, ToolContext context, CancellationToken cancellationToken)
    {
        var input = JsonNode.Parse(string.IsNullOrWhiteSpace(inputJson) ? "{}" : inputJson);
        var dias = Math.Clamp(input?["dias"]?.GetValue<int>() ?? 30, 1, 90);
        var ids = (input?["contaBancariaIds"] as JsonArray)?
            .Select(n => Guid.TryParse(n?.GetValue<string>(), out var id) ? id
                : throw new ArgumentException("contaBancariaIds deve conter IDs (GUID)."))
            .Distinct().ToArray();
        var hoje = DataReferencia.Hoje(clock);

        var fluxo = await fluxoCaixa.ObterFluxoCaixaAsync(new DashboardFluxoCaixaQueryRequest
        {
            DataInicial = hoje,
            Dias = dias,
            Visao = DashboardFluxoCaixaVisao.Caixa,
            ContaBancariaIds = ids is { Length: > 0 } ? ids : null
        }, cancellationToken);

        return AgenteJson.Serializar(new
        {
            periodoInicio = fluxo.DataInicial.ToString("dd/MM/yyyy"),
            periodoFim = fluxo.DataInicial.AddDays(fluxo.Dias - 1).ToString("dd/MM/yyyy"),
            saldoInicial = fluxo.Itens.FirstOrDefault()?.SaldoInicial ?? 0m,
            totalEntradas = fluxo.Itens.Sum(d => d.EntradasPrevistas),
            totalSaidas = fluxo.Itens.Sum(d => d.SaidasPrevistas),
            saldoFinalPrevisto = fluxo.Itens.LastOrDefault()?.SaldoFinalPrevisto ?? 0m,
            diasComRiscoNegativo = fluxo.Itens.Count(d => d.RiscoSaldoNegativo),
            projecao = fluxo.Itens.Select(d => new
            {
                data = d.Data.ToString("dd/MM/yyyy"),
                saldoInicial = d.SaldoInicial,
                entradas = d.EntradasPrevistas,
                saidas = d.SaidasPrevistas,
                saldoFinal = d.SaldoFinalPrevisto,
                riscoNegativo = d.RiscoSaldoNegativo
            })
        });
    }
}
