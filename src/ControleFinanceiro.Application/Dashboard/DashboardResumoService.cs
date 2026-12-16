using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Contracts.Dashboard;
using ControleFinanceiro.Domain.Financeiro;
using ControleFinanceiro.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Application.Dashboard;

public interface IDashboardResumoService
{
    Task<DashboardResumoResponse> ObterResumoAsync(DashboardResumoQueryRequest query, CancellationToken cancellationToken);

    /// <summary>
    /// Lista completa das pendências (vencidas e a vencer) que compõem os totais do resumo e os blocos
    /// Agenda e Pendências do dashboard. O resumo devolve só as 5/10 primeiras; aqui vêm todas.
    /// </summary>
    Task<DashboardPendenciasResultado> ListarPendenciasAsync(DashboardResumoQueryRequest query, CancellationToken cancellationToken);
}

public sealed class DashboardResumoService(IAppDbContext dbContext, DashboardDbHelpers db, IClock clock) : IDashboardResumoService
{
    public async Task<DashboardPendenciasResultado> ListarPendenciasAsync(DashboardResumoQueryRequest query, CancellationToken cancellationToken)
    {
        var hoje = DataReferencia.Hoje(clock);
        var (dataReferencia, dataFinal) = ResolverJanela(query, hoje);
        var aPagar = await CarregarPendenciasAPagarAsync(dataFinal, query.ContaBancariaIds, cancellationToken);
        var aReceber = await CarregarPendenciasAReceberAsync(dataFinal, query.ContaBancariaIds, cancellationToken);
        var pendencias = aPagar.Concat(aReceber).ToList();
        var corteVencidas = dataReferencia < hoje ? dataReferencia : hoje;
        var pessoas = await db.CarregarPessoasAsync(
            pendencias.Where(p => p.PessoaId.HasValue).Select(p => p.PessoaId!.Value).Distinct().ToArray(),
            cancellationToken);
        var vencidas = pendencias.Where(p => p.DataVencimento < corteVencidas)
            .OrderBy(p => p.DataVencimento).ThenBy(p => p.Descricao)
            .Select(p => MapearPendencia(p, pessoas, vencida: true)).ToList();
        var aVencer = pendencias.Where(p => p.DataVencimento >= corteVencidas)
            .OrderBy(p => p.DataVencimento).ThenBy(p => p.Descricao)
            .Select(p => MapearPendencia(p, pessoas, vencida: false)).ToList();
        return new DashboardPendenciasResultado(dataReferencia, dataFinal, corteVencidas, vencidas, aVencer);
    }

    private static (DateOnly DataReferencia, DateOnly DataFinal) ResolverJanela(DashboardResumoQueryRequest query, DateOnly hoje)
    {
        if (!string.IsNullOrWhiteSpace(query.MesReferencia))
        {
            var inicioMes = DashboardHelpers.ParseMesReferencia(query.MesReferencia);
            var fimMes = inicioMes.AddMonths(1).AddDays(-1);
            return (hoje >= inicioMes && hoje <= fimMes ? hoje : inicioMes, fimMes);
        }
        var dataReferencia = query.DataReferencia ?? hoje;
        return (dataReferencia, dataReferencia.AddDays(query.DiasProjetados));
    }

    public async Task<DashboardResumoResponse> ObterResumoAsync(DashboardResumoQueryRequest query, CancellationToken cancellationToken)
    {
        var hoje = DataReferencia.Hoje(clock);
        DateOnly dataReferencia;
        DateOnly dataFinal;

        if (!string.IsNullOrWhiteSpace(query.MesReferencia))
        {
            var inicioMes = DashboardHelpers.ParseMesReferencia(query.MesReferencia);
            var fimMes = inicioMes.AddMonths(1).AddDays(-1);
            dataReferencia = hoje >= inicioMes && hoje <= fimMes ? hoje : inicioMes;
            dataFinal = fimMes;
        }
        else
        {
            dataReferencia = query.DataReferencia ?? hoje;
            dataFinal = dataReferencia.AddDays(query.DiasProjetados);
        }

        var contaBancariaIds = query.ContaBancariaIds;

        var saldoAtual = await db.CalcularSaldoRealizadoAteAsync(DateOnly.MaxValue, contaBancariaIds, cancellationToken);

        // Uma única lista de pendências alimenta o card, a contagem, o bloco "Pendências" e o
        // projetado: os números não podem divergir entre si (ver CarregarPendenciasAPagarAsync).
        var aPagar = await CarregarPendenciasAPagarAsync(dataFinal, contaBancariaIds, cancellationToken);
        var aReceber = await CarregarPendenciasAReceberAsync(dataFinal, contaBancariaIds, cancellationToken);
        var pendencias = aPagar.Concat(aReceber).ToList();

        var totalAPagar = Somar(aPagar);
        var totalAReceber = Somar(aReceber);

        // Vencida é o que venceu antes de hoje; num mês futuro, o que vence até lá ainda está "a vencer".
        var corteVencidas = dataReferencia < hoje ? dataReferencia : hoje;
        var vencidas = pendencias.Where(p => p.DataVencimento < corteVencidas).ToList();
        var aVencer = pendencias.Where(p => p.DataVencimento >= corteVencidas).ToList();

        var pessoas = await db.CarregarPessoasAsync(
            pendencias.Where(p => p.PessoaId.HasValue).Select(p => p.PessoaId!.Value).Distinct().ToArray(),
            cancellationToken);

        var contasVencidas = vencidas
            .OrderBy(p => p.DataVencimento).ThenBy(p => p.Descricao).Take(5)
            .Select(p => MapearPendencia(p, pessoas, vencida: true)).ToList();
        var contasAVencer = aVencer
            .OrderBy(p => p.DataVencimento).ThenBy(p => p.Descricao).Take(10)
            .Select(p => MapearPendencia(p, pessoas, vencida: false)).ToList();
        var movimentacoesRecentes = await CarregarMovimentacoesRecentesAsync(dataReferencia, contaBancariaIds, cancellationToken);

        var saldoProjetado = decimal.Round(saldoAtual + totalAReceber - totalAPagar, 2, MidpointRounding.AwayFromZero);

        return new DashboardResumoResponse(
            saldoAtual, totalAPagar, totalAReceber,
            saldoProjetado, saldoProjetado < 0,
            contasVencidas, contasAVencer, movimentacoesRecentes)
        {
            QuantidadeAPagar = aPagar.Count,
            QuantidadeAReceber = aReceber.Count,
            TotalAPagarVencido = Somar(vencidas.Where(p => p.Tipo != TipoContaReceber)),
            TotalAReceberVencido = Somar(vencidas.Where(p => p.Tipo == TipoContaReceber)),
            QuantidadeAPagarVencidas = vencidas.Count(p => p.Tipo != TipoContaReceber),
            QuantidadeAReceberVencidas = vencidas.Count(p => p.Tipo == TipoContaReceber),
            QuantidadeVencidas = vencidas.Count,
            QuantidadeAVencer = aVencer.Count
        };
    }

    private const string TipoContaPagar = "ContaPagar";
    private const string TipoContaReceber = "ContaReceber";
    private const string TipoFaturaCartao = "FaturaCartao";

    private static readonly Guid[] StatusEmAberto =
        [StatusConta.PendenteId, StatusConta.VencidaId, StatusConta.ParcialId, StatusConta.FuturoId];

    private sealed record Pendencia(
        Guid Id, string Tipo, string Descricao, Guid? PessoaId, string? PessoaNome,
        DateOnly DataVencimento, decimal Saldo, string StatusCodigo, string StatusNome);

    private static decimal Somar(IEnumerable<Pendencia> pendencias) =>
        decimal.Round(pendencias.Sum(p => p.Saldo), 2, MidpointRounding.AwayFromZero);

    /// <summary>
    /// "A pagar" do dashboard: saldo em aberto (valor líquido menos o já pago das parciais) de cada
    /// obrigação com vencimento até o fim do período — inclusive as vencidas de meses anteriores, que
    /// continuam devidas e saem do saldo projetado. Entram as contas pendentes, vencidas, parciais e
    /// futuras do período. Compras no cartão (<c>CartaoId</c> preenchido, status "Em fatura") não são
    /// pagas uma a uma: entram pela fatura, uma vez só — pela conta consolidada da fatura quando ela
    /// existe, ou pelo valor da fatura (o do documento importado, senão a soma dos itens) enquanto a
    /// fatura não paga ainda não tem conta. Com filtro de contas bancárias entram as da(s) conta(s) e as
    /// sem conta definida; a fatura sem conta usa a conta de pagamento do cartão.
    /// </summary>
    private async Task<List<Pendencia>> CarregarPendenciasAPagarAsync(
        DateOnly dataFinal, IReadOnlyCollection<Guid>? contaBancariaIds, CancellationToken cancellationToken)
    {
        var ids = contaBancariaIds is { Count: > 0 } ? contaBancariaIds.ToArray() : null;

        var consulta = dbContext.ContasPagar.AsNoTracking()
            .Where(c => c.CartaoId == null &&
                        StatusEmAberto.Contains(c.StatusContaId) &&
                        c.DataVencimento <= dataFinal);
        if (ids is not null)
            consulta = consulta.Where(c => c.ContaBancariaId == null || ids.Contains(c.ContaBancariaId.Value));

        var contas = await consulta
            .Select(c => new
            {
                c.Id, c.Descricao, c.RecebedorId, c.DataVencimento, c.ValorLiquido, c.StatusContaId,
                ValorPago = c.StatusContaId == StatusConta.ParcialId
                    ? dbContext.MovimentacoesFinanceiras
                        .Where(m => m.ContaPagarId == c.Id &&
                                    m.Natureza == NaturezaMovimentacao.Realizada &&
                                    m.StatusMovimentacaoId != StatusMovimentacao.CanceladaId)
                        .Sum(m => (decimal?)m.Valor) ?? 0m
                    : 0m
            })
            .ToListAsync(cancellationToken);

        var pendencias = contas
            .Select(c => CriarPendenciaConta(c.Id, TipoContaPagar, c.Descricao, c.RecebedorId, c.DataVencimento, c.ValorLiquido - c.ValorPago, c.StatusContaId))
            .Where(p => p.Saldo > 0)
            .ToList();

        // Fatura não paga, do período, que ainda não tem conta consolidada (não cancelada).
        var faturas = await (
                from fatura in dbContext.FaturasCartao.AsNoTracking()
                join cartao in dbContext.Cartoes.AsNoTracking() on fatura.CartaoId equals cartao.Id
                where fatura.Status != StatusFaturaCartao.Paga &&
                      fatura.DataVencimento <= dataFinal &&
                      fatura.ValorTotal > 0 &&
                      !dbContext.ContasPagar.Any(c => c.FaturaCartaoId == fatura.Id &&
                                                      c.CartaoId == null &&
                                                      c.StatusContaId != StatusConta.CanceladaId)
                select new
                {
                    fatura.Id, fatura.Competencia, fatura.DataVencimento, fatura.ValorTotal, fatura.Status,
                    CartaoNome = cartao.Nome,
                    ContaBancariaId = fatura.ContaBancariaPagamentoId ?? cartao.ContaBancariaPagamentoPadraoId
                })
            .ToListAsync(cancellationToken);

        pendencias.AddRange(faturas
            .Where(f => ids is null || f.ContaBancariaId == null || ids.Contains(f.ContaBancariaId.Value))
            .Select(f => new Pendencia(
                f.Id, TipoFaturaCartao, $"Fatura {f.CartaoNome} {f.Competencia}", null, f.CartaoNome,
                f.DataVencimento, f.ValorTotal,
                f.Status == StatusFaturaCartao.Fechada ? "FATURA_FECHADA" : "FATURA_ABERTA",
                f.Status == StatusFaturaCartao.Fechada ? "Fatura fechada" : "Fatura aberta")));

        return pendencias;
    }

    /// <summary>"A receber": mesmas regras do "a pagar" (saldo em aberto, vencidas inclusive, filtro de conta).</summary>
    private async Task<List<Pendencia>> CarregarPendenciasAReceberAsync(
        DateOnly dataFinal, IReadOnlyCollection<Guid>? contaBancariaIds, CancellationToken cancellationToken)
    {
        var consulta = dbContext.ContasReceber.AsNoTracking()
            .Where(c => StatusEmAberto.Contains(c.StatusContaId) && c.DataVencimento <= dataFinal);
        if (contaBancariaIds is { Count: > 0 })
        {
            var ids = contaBancariaIds.ToArray();
            consulta = consulta.Where(c => c.ContaBancariaId == null || ids.Contains(c.ContaBancariaId.Value));
        }

        var contas = await consulta
            .Select(c => new
            {
                c.Id, c.Descricao, c.PagadorId, c.DataVencimento, c.ValorLiquido, c.StatusContaId,
                ValorRecebido = c.StatusContaId == StatusConta.ParcialId
                    ? dbContext.MovimentacoesFinanceiras
                        .Where(m => m.ContaReceberId == c.Id &&
                                    m.Natureza == NaturezaMovimentacao.Realizada &&
                                    m.StatusMovimentacaoId != StatusMovimentacao.CanceladaId)
                        .Sum(m => (decimal?)m.Valor) ?? 0m
                    : 0m
            })
            .ToListAsync(cancellationToken);

        return contas
            .Select(c => CriarPendenciaConta(c.Id, TipoContaReceber, c.Descricao, c.PagadorId, c.DataVencimento, c.ValorLiquido - c.ValorRecebido, c.StatusContaId))
            .Where(p => p.Saldo > 0)
            .ToList();
    }

    private static Pendencia CriarPendenciaConta(
        Guid id, string tipo, string descricao, Guid pessoaId, DateOnly dataVencimento, decimal saldo, Guid statusId)
    {
        var status = DashboardHelpers.StatusContasLookup.GetValueOrDefault(statusId, new StatusContaInfo(string.Empty, string.Empty));
        return new Pendencia(id, tipo, descricao, pessoaId, null, dataVencimento,
            decimal.Round(saldo, 2, MidpointRounding.AwayFromZero), status.Codigo, status.Nome);
    }

    private static DashboardContaResumoResponse MapearPendencia(
        Pendencia p, IReadOnlyDictionary<Guid, string> pessoas, bool vencida)
    {
        var pessoaNome = p.PessoaNome ?? (p.PessoaId.HasValue ? pessoas.GetValueOrDefault(p.PessoaId.Value, string.Empty) : string.Empty);
        return vencida
            ? new DashboardContaResumoResponse(p.Id, p.Tipo, p.Descricao, pessoaNome, p.DataVencimento, p.Saldo, "VENCIDA", "Vencida")
            : new DashboardContaResumoResponse(p.Id, p.Tipo, p.Descricao, pessoaNome, p.DataVencimento, p.Saldo, p.StatusCodigo, p.StatusNome);
    }

    private async Task<IReadOnlyList<DashboardMovimentacaoResumoResponse>> CarregarMovimentacoesRecentesAsync(
        DateOnly dataReferencia, IReadOnlyCollection<Guid>? contaBancariaIds, CancellationToken cancellationToken)
    {
        var query = dbContext.MovimentacoesFinanceiras.AsNoTracking()
            .Where(m => m.Natureza == NaturezaMovimentacao.Realizada &&
                        m.StatusMovimentacaoId != StatusMovimentacao.CanceladaId &&
                        m.DataMovimentacao <= dataReferencia);

        if (contaBancariaIds is { Count: > 0 })
            query = query.Where(m => m.ContaBancariaId != null && contaBancariaIds.Contains(m.ContaBancariaId.Value));

        var movimentacoes = await query
            .OrderByDescending(m => m.DataMovimentacao).ThenByDescending(m => m.CreatedAtUtc).Take(10)
            .ToListAsync(cancellationToken);

        return movimentacoes.Select(m => new DashboardMovimentacaoResumoResponse(
            m.Id, m.DataMovimentacao,
            DashboardHelpers.MapearTipoMovimentacao(m.Tipo),
            DashboardHelpers.MapearNaturezaMovimentacao(m.Natureza),
            m.Valor, DashboardHelpers.TruncarObservacao(m.Observacao),
            m.ContaPagarId, m.ContaReceberId, m.FaturaCartaoId)).ToList();
    }
}

/// <summary>Pendências completas do dashboard (mesma lista dos totais do resumo).</summary>
public sealed record DashboardPendenciasResultado(
    DateOnly DataReferencia,
    DateOnly DataFinal,
    DateOnly CorteVencidas,
    IReadOnlyList<DashboardContaResumoResponse> Vencidas,
    IReadOnlyList<DashboardContaResumoResponse> AVencer);
