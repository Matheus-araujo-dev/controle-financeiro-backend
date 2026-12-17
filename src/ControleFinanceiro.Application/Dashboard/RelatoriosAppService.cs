using System.Globalization;
using ControleFinanceiro.Application.Common.Validation;
using ControleFinanceiro.Application.Financeiro.ContasPagar;
using ControleFinanceiro.Application.Financeiro.ContasReceber;
using ControleFinanceiro.Application.Financeiro.Recorrencias;
using ControleFinanceiro.Contracts.Dashboard;
using ControleFinanceiro.Contracts.Financeiro.Common;
using ControleFinanceiro.Contracts.Financeiro.ContasPagar;
using ControleFinanceiro.Contracts.Financeiro.ContasReceber;
using ControleFinanceiro.SharedKernel.Abstractions;

namespace ControleFinanceiro.Application.Dashboard;

/// <summary>
/// Relatórios que antes eram montados só no frontend (DRE doméstica, Alertas inteligentes e aging da
/// Inadimplência). A tela (/api/v1/relatorios/*) e o MCP (buscar_dashboard) consomem estes métodos.
/// </summary>
public sealed class RelatoriosAppService(
    DashboardAppService dashboard,
    IContaPagarQueryService contasPagar,
    IContaReceberQueryService contasReceber,
    RecorrenciaAppService recorrencias,
    IClock clock)
{
    private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");

    /// <summary>Limites das faixas de atraso, em dias (até 7, 8–15, 16–30, acima de 30).</summary>
    public static readonly (int Ate, string Nome)[] FaixasAtraso =
        [(7, "Até 7 dias"), (15, "8 a 15 dias"), (30, "16 a 30 dias"), (int.MaxValue, "Acima de 30 dias")];

    public const decimal LimiteVariacaoPercentual = 20m;

    private string Mes(string? mesReferencia)
    {
        if (string.IsNullOrWhiteSpace(mesReferencia))
            return DataReferencia.Hoje(clock).ToString("yyyy-MM", CultureInfo.InvariantCulture);
        return DashboardHelpers.ParseMesReferencia(mesReferencia).ToString("yyyy-MM", CultureInfo.InvariantCulture);
    }

    // ── DRE ──────────────────────────────────────────────────────────────────

    public async Task<RelatorioDreResponse> ObterDreAsync(RelatorioDreQueryRequest query, CancellationToken ct)
    {
        var mes = Mes(query.MesReferencia);
        var resumo = await dashboard.ObterContasGerenciaisResumoAsync(new DashboardContaGerencialResumoQueryRequest
        {
            MesReferencia = mes,
            ResponsavelId = query.ResponsavelId
        }, ct);

        List<RelatorioDreLinhaResponse> Linhas(string tipo, decimal total) => resumo.Itens
            .Where(i => i.Tipo == tipo)
            .Select(i => new RelatorioDreLinhaResponse(i.ContaGerencialId, i.Codigo, i.Descricao, i.ValorTotal,
                total != 0 ? decimal.Round(i.ValorTotal / total * 100m, 1, MidpointRounding.AwayFromZero) : null))
            .ToList();

        return new RelatorioDreResponse(mes, "vencimento",
            Linhas("Receita", resumo.TotalReceitas), resumo.TotalReceitas,
            Linhas("Despesa", resumo.TotalDespesas), resumo.TotalDespesas,
            resumo.Saldo);
    }

    // ── Alertas inteligentes ─────────────────────────────────────────────────

    public async Task<RelatorioAlertasInteligentesResponse> ObterAlertasInteligentesAsync(
        RelatorioAlertasInteligentesQueryRequest query, CancellationToken ct)
    {
        var mes = Mes(query.MesReferencia);
        var alertas = new List<RelatorioAlertaInteligenteResponse>();

        var resumo = await dashboard.ObterResumoAsync(new DashboardResumoQueryRequest { MesReferencia = mes }, ct);
        var totalVencido = resumo.TotalAPagarVencido + resumo.TotalAReceberVencido;
        if (resumo.QuantidadeVencidas > 0)
            alertas.Add(new("contas-vencidas", "danger",
                Plural(resumo.QuantidadeVencidas, "conta vencida", "contas vencidas"),
                $"Total em aberto: {Moeda(totalVencido)}. Regularize para evitar juros e negativação.",
                "warning", totalVencido, resumo.QuantidadeVencidas));
        else
            alertas.Add(new("sem-contas-vencidas", "info", "Nenhuma conta vencida",
                "Todas as contas do período estão em dia.", "check_circle", 0m, 0));

        if (resumo.SaldoAtual < 0)
            alertas.Add(new("saldo-negativo", "danger", "Saldo atual negativo",
                $"Saldo atual de {Moeda(resumo.SaldoAtual)}. Revise as movimentações.", "account_balance_wallet", resumo.SaldoAtual, null));

        var fluxo = await dashboard.ObterFluxoCaixaAsync(new DashboardFluxoCaixaQueryRequest { MesReferencia = mes }, ct);
        var diasRisco = fluxo.Itens.Count(i => i.RiscoSaldoNegativo);
        if (diasRisco > 0)
            alertas.Add(new("fluxo-risco", "warning", $"Risco de saldo negativo em {Plural(diasRisco, "dia", "dias")}",
                $"A projeção de fluxo de caixa indica dias com saldo negativo nos próximos {fluxo.Dias} dias. Antecipe receitas ou adie despesas.",
                "trending_down", null, diasRisco));

        var comparativo = await dashboard.ObterComparativoMensalAsync(
            new DashboardComparativoMensalQueryRequest { Meses = 2, MesReferencia = mes }, ct);
        var atual = comparativo.Itens.LastOrDefault();
        if (atual?.VariacaoDespesas is { } varD && varD > LimiteVariacaoPercentual)
            alertas.Add(new("despesa-alta", "warning", $"Despesas {Percentual(varD)} acima do mês anterior",
                $"Em {atual.CompetenciaLabel} as despesas subiram consideravelmente em relação ao período anterior. Verifique os lançamentos.",
                "arrow_upward", atual.Despesas, null));
        if (atual?.VariacaoReceitas is { } varR && varR < -LimiteVariacaoPercentual)
            alertas.Add(new("receita-queda", "warning", $"Receitas {Percentual(Math.Abs(varR))} abaixo do mês anterior",
                $"As receitas em {atual.CompetenciaLabel} caíram em relação ao mês anterior. Monitore o fluxo de entrada.",
                "arrow_downward", atual.Receitas, null));

        // Comprometimento é saída: só recorrências de contas a pagar ativas e não encerradas.
        var recs = (await recorrencias.ListarAsync(new RecorrenciaListQueryRequest { Ativa = true, Tipo = "Pagar", PageSize = 1000 }, ct))
            .Items.Where(r => r.Ativa && !r.Encerrada && r.ContaOrigemTipo == "ContaPagar").ToList();
        var totalRec = recs.Sum(r => r.ValorLiquido);
        if (totalRec > 0)
            alertas.Add(new("recorrencias-ativas", "info",
                Plural(recs.Count, "despesa recorrente ativa", "despesas recorrentes ativas"),
                $"Comprometimento mensal automático de {Moeda(totalRec)}.", "sync", totalRec, recs.Count));

        var ordem = new Dictionary<string, int> { ["danger"] = 0, ["warning"] = 1, ["info"] = 2 };
        return new RelatorioAlertasInteligentesResponse(mes, alertas.OrderBy(a => ordem[a.Severidade]).ToList());
    }

    // ── Inadimplência ────────────────────────────────────────────────────────

    public async Task<RelatorioInadimplenciaResponse> ObterInadimplenciaAsync(
        RelatorioInadimplenciaQueryRequest query, CancellationToken ct)
    {
        var mes = Mes(query.MesReferencia);
        var tipos = (query.Tipo ?? []).Where(t => !string.IsNullOrWhiteSpace(t)).Select(t => t.Trim().ToLowerInvariant()).Distinct().ToList();
        var invalido = tipos.FirstOrDefault(t => t is not ("pagar" or "receber"));
        if (invalido is not null)
            throw ValidationExceptionFactory.Create("Tipo", $"Tipo '{invalido}' inválido. Use pagar e/ou receber.");
        var inicio = DashboardHelpers.ParseMesReferencia(mes);
        var fimMes = inicio.AddMonths(1).AddDays(-1);
        var hoje = DataReferencia.Hoje(clock);
        var search = string.IsNullOrWhiteSpace(query.Search) ? null : query.Search.Trim();
        var itens = new List<RelatorioInadimplenciaItemResponse>();

        if (tipos.Count == 0 || tipos.Contains("pagar"))
        {
            for (var page = 1; ; page++)
            {
                var r = await contasPagar.ListarAsync(new ContaPagarListQueryRequest
                {
                    Page = page, PageSize = 1000, Search = search, StatusCodigos = ["VENCIDA"],
                    DataVencimentoFinal = fimMes,
                    PagadorIds = query.ResponsavelId is { } p ? [p] : null,
                    SortBy = "dataVencimento"
                }, ct);
                itens.AddRange(r.Items.Select(i => Item(i.Id, "pagar", i.Descricao, i.RecebedorNome, i.DataVencimento, i.ValorLiquido, i.StatusNome, hoje)));
                if (page >= r.TotalPages) break;
            }
        }

        if (tipos.Count == 0 || tipos.Contains("receber"))
        {
            for (var page = 1; ; page++)
            {
                var r = await contasReceber.ListarAsync(new ContaReceberListQueryRequest
                {
                    Page = page, PageSize = 1000, Search = search, StatusCodigos = ["VENCIDA"],
                    DataVencimentoFinal = fimMes,
                    RecebedorIds = query.ResponsavelId is { } p ? [p] : null,
                    SortBy = "dataVencimento"
                }, ct);
                itens.AddRange(r.Items.Select(i => Item(i.Id, "receber", i.Descricao, i.PagadorNome, i.DataVencimento, i.ValorLiquido, i.StatusNome, hoje)));
                if (page >= r.TotalPages) break;
            }
        }

        var ordenados = itens.OrderByDescending(i => i.DiasAtraso).ThenBy(i => i.DataVencimento).ToList();
        var faixas = FaixasAtraso
            .Select(f => new RelatorioInadimplenciaFaixaResponse(f.Nome,
                ordenados.Count(i => i.Faixa == f.Nome), ordenados.Where(i => i.Faixa == f.Nome).Sum(i => i.Valor)))
            .ToList();
        return new RelatorioInadimplenciaResponse(mes, hoje, ordenados.Count, ordenados.Sum(i => i.Valor),
            ordenados.Count == 0 ? 0 : ordenados.Max(i => i.DiasAtraso), faixas, ordenados);
    }

    public static int DiasAtraso(DateOnly vencimento, DateOnly hoje) => Math.Max(0, hoje.DayNumber - vencimento.DayNumber);

    public static string FaixaAtraso(int dias) => FaixasAtraso.First(f => dias <= f.Ate).Nome;

    private static RelatorioInadimplenciaItemResponse Item(Guid id, string tipo, string descricao, string? pessoa,
        DateOnly vencimento, decimal valor, string status, DateOnly hoje)
    {
        var dias = DiasAtraso(vencimento, hoje);
        return new(id, tipo, descricao, pessoa, vencimento, valor, status, dias, FaixaAtraso(dias));
    }

    private static string Plural(int n, string singular, string plural) => $"{n} {(n == 1 ? singular : plural)}";
    private static string Moeda(decimal v) => v.ToString("C", PtBr);
    private static string Percentual(decimal v) => $"{v.ToString("0.#", PtBr)}%";
}
