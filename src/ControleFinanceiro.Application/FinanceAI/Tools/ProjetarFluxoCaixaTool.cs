using System.Text.Json;
using System.Text.Json.Nodes;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.Financeiro.Faturas;
using ControleFinanceiro.Domain.Financeiro;
using ControleFinanceiro.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Application.FinanceAI.Tools;

public sealed class ProjetarFluxoCaixaTool(IAppDbContext db, IClock clock) : IFinanceTool
{
    private static readonly Guid[] StatusEmAberto =
        [StatusConta.PendenteId, StatusConta.VencidaId, StatusConta.ParcialId, StatusConta.FuturoId, StatusConta.EmFaturaId];

    public string Name => "projetar_fluxo_caixa";
    public string Description => "Projeta o fluxo de caixa diário para os próximos dias com base nas contas a pagar e receber em aberto (inclusive atrasadas, parciais, futuras e compras em fatura) e no saldo atual das contas bancárias. Identifica dias com risco de saldo negativo.";
    public string InputSchema => """
        {
          "type": "object",
          "properties": {
            "dias": { "type": "integer", "description": "Quantidade de dias para projetar (padrão 30, máximo 90)" }
          }
        }
        """;

    public async Task<string> ExecuteAsync(string inputJson, ToolContext context, CancellationToken cancellationToken)
    {
        var input = JsonNode.Parse(inputJson);
        var dias = input?["dias"]?.GetValue<int>() ?? 30;
        if (dias < 1) dias = 1;
        if (dias > 90) dias = 90;

        var hoje = DataReferencia.Hoje(clock);
        var dataFim = hoje.AddDays(dias - 1);

        var saldoContas = await SaldoContasBancarias.TotalAsync(db, hoje, cancellationToken);

        // LOG-15: tudo o que está em aberto (Pendente, Vencida, Parcial pelo saldo, Futuro e compras em
        // fatura), sem a conta consolidada da fatura. O que já venceu e não foi pago entra no dia de hoje.
        var contasPagar = (await db.ContasPagar.AsNoTracking()
                .SemContaConsolidadaDeFatura()
                .Where(cp => cp.DataVencimento <= dataFim && StatusEmAberto.Contains(cp.StatusContaId))
                .Select(cp => new
                {
                    cp.DataVencimento,
                    Saldo = cp.ValorLiquido - (db.MovimentacoesFinanceiras
                        .Where(m => m.ContaPagarId == cp.Id && m.Natureza == NaturezaMovimentacao.Realizada
                            && m.StatusMovimentacaoId != StatusMovimentacao.CanceladaId)
                        .Sum(m => (decimal?)m.Valor) ?? 0m)
                })
                .ToListAsync(cancellationToken))
            .Where(c => c.Saldo > 0)
            .Select(c => new FluxoCaixaEvento(c.DataVencimento < hoje ? hoje : c.DataVencimento, TipoMovimentacao.Saida, c.Saldo))
            .ToList();

        var contasReceber = (await db.ContasReceber.AsNoTracking()
                .Where(cr => cr.DataVencimento <= dataFim && StatusEmAberto.Contains(cr.StatusContaId))
                .Select(cr => new
                {
                    cr.DataVencimento,
                    Saldo = cr.ValorLiquido - (db.MovimentacoesFinanceiras
                        .Where(m => m.ContaReceberId == cr.Id && m.Natureza == NaturezaMovimentacao.Realizada
                            && m.StatusMovimentacaoId != StatusMovimentacao.CanceladaId)
                        .Sum(m => (decimal?)m.Valor) ?? 0m)
                })
                .ToListAsync(cancellationToken))
            .Where(c => c.Saldo > 0)
            .Select(c => new FluxoCaixaEvento(c.DataVencimento < hoje ? hoje : c.DataVencimento, TipoMovimentacao.Entrada, c.Saldo))
            .ToList();

        var eventos = contasPagar.Concat(contasReceber).ToList();

        var projecao = FluxoCaixaDiario.Projetar(hoje, dias, saldoContas, eventos);

        var diasComRisco = projecao.Where(d => d.RiscoSaldoNegativo).ToList();

        var resumoDiario = projecao.Select(d => new
        {
            data = d.Data.ToString("dd/MM/yyyy"),
            saldoInicial = d.SaldoInicial,
            entradas = d.EntradasPrevistas,
            saidas = d.SaidasPrevistas,
            saldoFinal = d.SaldoFinalPrevisto,
            riscoNegativo = d.RiscoSaldoNegativo
        }).ToList();

        return JsonSerializer.Serialize(new
        {
            periodoInicio = hoje.ToString("dd/MM/yyyy"),
            periodoFim = dataFim.ToString("dd/MM/yyyy"),
            saldoInicial = saldoContas,
            totalEntradas = projecao.Sum(d => d.EntradasPrevistas),
            totalSaidas = projecao.Sum(d => d.SaidasPrevistas),
            saldoFinalPrevisto = projecao.LastOrDefault()?.SaldoFinalPrevisto ?? saldoContas,
            diasComRiscoNegativo = diasComRisco.Count,
            projecao = resumoDiario
        });
    }
}
