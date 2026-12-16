using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.Financeiro.Faturas;
using ControleFinanceiro.Contracts.Dashboard;
using ControleFinanceiro.Domain.Financeiro;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Application.Dashboard;

/// <summary>
/// Regra ÚNICA do resultado do mês (receitas, despesas e saldo), usada pelo widget Receitas vs Despesas,
/// relatório, fluxo do MCP, comparar meses e pela composição (drill-down). Nenhuma outra consulta soma
/// receita/despesa do mês por conta própria.
/// <list type="bullet">
/// <item>Entra pela <b>data de vencimento</b> da conta (mesma base dos cards a pagar/a receber).</item>
/// <item>Canceladas ficam fora; liquidadas, parciais, pendentes, vencidas e em fatura entram pelo valor líquido.</item>
/// <item>Cartão: entra cada compra/parcela (item da fatura) no mês do seu vencimento. A conta consolidada
/// da fatura é só o instrumento de pagamento e não entra (INT-16) — pagar a fatura não é despesa nova.</item>
/// <item>Transferência entre contas não é conta a pagar/receber: não é receita nem despesa.</item>
/// <item>Reembolso: a despesa de origem é despesa e a conta a receber do reembolso é receita, cada uma no
/// mês do seu vencimento.</item>
/// </list>
/// </summary>
public static class ResultadoMes
{
    public static IQueryable<ContaPagar> Despesas(IAppDbContext db, DateOnly inicio, DateOnly fim) =>
        db.ContasPagar.AsNoTracking()
            .SemContaConsolidadaDeFatura()
            .Where(c => c.StatusContaId != StatusConta.CanceladaId
                        && c.DataVencimento >= inicio && c.DataVencimento <= fim);

    public static IQueryable<ContaReceber> Receitas(IAppDbContext db, DateOnly inicio, DateOnly fim) =>
        db.ContasReceber.AsNoTracking()
            .Where(c => c.StatusContaId != StatusConta.CanceladaId
                        && c.DataVencimento >= inicio && c.DataVencimento <= fim);

    public static (DateOnly Inicio, DateOnly Fim) Mes(int ano, int mes)
    {
        var inicio = new DateOnly(ano, mes, 1);
        return (inicio, inicio.AddMonths(1).AddDays(-1));
    }

    public sealed record Totais(decimal Receitas, decimal Despesas)
    {
        public decimal Saldo => Receitas - Despesas;
    }

    public static async Task<Totais> TotaisAsync(IAppDbContext db, DateOnly inicio, DateOnly fim, CancellationToken ct)
    {
        var despesas = await Despesas(db, inicio, fim).SumAsync(c => (decimal?)c.ValorLiquido, ct) ?? 0m;
        var receitas = await Receitas(db, inicio, fim).SumAsync(c => (decimal?)c.ValorLiquido, ct) ?? 0m;
        return new Totais(Arredondar(receitas), Arredondar(despesas));
    }

    /// <summary>Totais por mês (chave = primeiro dia) num intervalo de meses inteiros.</summary>
    public static async Task<Dictionary<DateOnly, Totais>> TotaisPorMesAsync(
        IAppDbContext db, DateOnly inicio, DateOnly fim, CancellationToken ct)
    {
        var despesas = await Despesas(db, inicio, fim)
            .GroupBy(c => new { c.DataVencimento.Year, c.DataVencimento.Month })
            .Select(g => new { g.Key.Year, g.Key.Month, Total = g.Sum(c => c.ValorLiquido) })
            .ToListAsync(ct);
        var receitas = await Receitas(db, inicio, fim)
            .GroupBy(c => new { c.DataVencimento.Year, c.DataVencimento.Month })
            .Select(g => new { g.Key.Year, g.Key.Month, Total = g.Sum(c => c.ValorLiquido) })
            .ToListAsync(ct);

        var d = despesas.ToDictionary(x => new DateOnly(x.Year, x.Month, 1), x => x.Total);
        var r = receitas.ToDictionary(x => new DateOnly(x.Year, x.Month, 1), x => x.Total);
        return d.Keys.Union(r.Keys).ToDictionary(
            k => k,
            k => new Totais(Arredondar(r.GetValueOrDefault(k)), Arredondar(d.GetValueOrDefault(k))));
    }

    /// <summary>Lançamentos que compõem o total exibido; a soma fecha centavo a centavo com <see cref="TotaisAsync"/>.</summary>
    public static async Task<DashboardResultadoMesComposicaoResponse> ComposicaoAsync(
        IAppDbContext db, int ano, int mes, string tipo, CancellationToken ct)
    {
        var (inicio, fim) = Mes(ano, mes);
        var ehReceita = string.Equals(tipo, "receitas", StringComparison.OrdinalIgnoreCase);

        List<DashboardResultadoMesItemResponse> itens;
        if (ehReceita)
        {
            itens = await Receitas(db, inicio, fim)
                .OrderBy(c => c.DataVencimento).ThenBy(c => c.Descricao)
                .Select(c => new DashboardResultadoMesItemResponse(
                    c.Id, "conta_receber", c.Descricao, c.DataVencimento, c.ValorLiquido,
                    c.StatusContaId.ToString(),
                    false))
                .ToListAsync(ct);
        }
        else
        {
            itens = await Despesas(db, inicio, fim)
                .OrderBy(c => c.DataVencimento).ThenBy(c => c.Descricao)
                .Select(c => new DashboardResultadoMesItemResponse(
                    c.Id, "conta_pagar", c.Descricao, c.DataVencimento, c.ValorLiquido,
                    c.StatusContaId.ToString(),
                    c.CartaoId != null))
                .ToListAsync(ct);
        }

        var nomes = StatusConta.Seeds().ToDictionary(s => s.Id.ToString(), s => s.Nome);
        itens = itens.Select(i => i with { Status = nomes.GetValueOrDefault(i.Status, i.Status) }).ToList();

        return new DashboardResultadoMesComposicaoResponse(
            $"{ano:D4}-{mes:D2}", ehReceita ? "receitas" : "despesas",
            Arredondar(itens.Sum(i => i.Valor)), itens.Count, itens);
    }

    private static decimal Arredondar(decimal valor) => decimal.Round(valor, 2, MidpointRounding.AwayFromZero);
}
