using System.Globalization;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.Common.Validation;
using ControleFinanceiro.Contracts.Dashboard;
using ControleFinanceiro.SharedKernel.Abstractions;

namespace ControleFinanceiro.Application.Dashboard;

public interface IDashboardComparativoMensalService
{
    Task<DashboardComparativoMensalResponse> ObterComparativoMensalAsync(DashboardComparativoMensalQueryRequest query, CancellationToken cancellationToken);
    Task<DashboardResultadoMesResponse> ObterResultadoMesAsync(int ano, int mes, CancellationToken cancellationToken);
    Task<DashboardResultadoMesComposicaoResponse> ObterComposicaoAsync(int ano, int mes, string tipo, CancellationToken cancellationToken);
}

public sealed class DashboardComparativoMensalService(IAppDbContext dbContext, IClock clock) : IDashboardComparativoMensalService
{
    private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");

    public async Task<DashboardComparativoMensalResponse> ObterComparativoMensalAsync(
        DashboardComparativoMensalQueryRequest query,
        CancellationToken cancellationToken)
    {
        // CC-10: mesma validação para API e MCP (o validador da API repete a regra): nada de corte silencioso.
        if (query.Meses is < DashboardComparativoMensalQueryValidator.MinimoMeses
            or > DashboardComparativoMensalQueryValidator.MaximoMeses)
            throw ValidationExceptionFactory.Create("Meses",
                $"Meses deve ficar entre {DashboardComparativoMensalQueryValidator.MinimoMeses} e {DashboardComparativoMensalQueryValidator.MaximoMeses}.");
        var meses = query.Meses;
        // Último mês do comparativo: o mês de referência da tela (padrão: mês atual).
        var hoje = string.IsNullOrWhiteSpace(query.MesReferencia)
            ? DataReferencia.Hoje(clock)
            : DashboardHelpers.ParseMesReferencia(query.MesReferencia);
        var inicioRange = new DateOnly(hoje.Year, hoje.Month, 1).AddMonths(-(meses - 1));
        var fimRange = new DateOnly(hoje.Year, hoje.Month, DateTime.DaysInMonth(hoje.Year, hoje.Month));

        // Regra única do resultado do mês (vencimento, sem consolidada de fatura, sem canceladas).
        var totais = await ResultadoMes.TotaisPorMesAsync(dbContext, inicioRange, fimRange, cancellationToken);

        var itens = new List<DashboardComparativoMensalItemResponse>(meses);

        for (var i = meses - 1; i >= 0; i--)
        {
            var data = new DateOnly(hoje.Year, hoje.Month, 1).AddMonths(-i);
            var chave = data;

            var t = totais.GetValueOrDefault(chave);
            var r = t?.Receitas ?? 0m;
            var d = t?.Despesas ?? 0m;

            var competencia = $"{data.Year:D4}-{data.Month:D2}";
            var nomesMes = PtBr.DateTimeFormat.GetMonthName(data.Month);
            var label = $"{char.ToUpperInvariant(nomesMes[0])}{nomesMes[1..3]}/{data.Year % 100:D2}";

            itens.Add(new DashboardComparativoMensalItemResponse(competencia, label, r, d, decimal.Round(r - d, 2, MidpointRounding.AwayFromZero), null, null));
        }

        for (var j = 1; j < itens.Count; j++)
        {
            var prev = itens[j - 1];
            var curr = itens[j];

            var varR = prev.Receitas != 0
                ? decimal.Round((curr.Receitas - prev.Receitas) / prev.Receitas * 100, 1, MidpointRounding.AwayFromZero)
                : (decimal?)null;

            var varD = prev.Despesas != 0
                ? decimal.Round((curr.Despesas - prev.Despesas) / prev.Despesas * 100, 1, MidpointRounding.AwayFromZero)
                : (decimal?)null;

            itens[j] = curr with { VariacaoReceitas = varR, VariacaoDespesas = varD };
        }

        return new DashboardComparativoMensalResponse(itens);
    }

    public async Task<DashboardResultadoMesResponse> ObterResultadoMesAsync(int ano, int mes, CancellationToken cancellationToken)
    {
        var (inicio, fim) = ResultadoMes.Mes(ano, mes);
        var totais = await ResultadoMes.TotaisAsync(dbContext, inicio, fim, cancellationToken);
        return new DashboardResultadoMesResponse($"{ano:D4}-{mes:D2}", totais.Receitas, totais.Despesas, totais.Saldo);
    }

    public Task<DashboardResultadoMesComposicaoResponse> ObterComposicaoAsync(int ano, int mes, string tipo, CancellationToken cancellationToken) =>
        ResultadoMes.ComposicaoAsync(dbContext, ano, mes, tipo, cancellationToken);
}
