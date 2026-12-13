using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Contracts.Dashboard;
using ControleFinanceiro.Domain.Financeiro;
using ControleFinanceiro.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Application.Dashboard;

public interface IDashboardResumoService
{
    Task<DashboardResumoResponse> ObterResumoAsync(DashboardResumoQueryRequest query, CancellationToken cancellationToken);
}

public sealed class DashboardResumoService(IAppDbContext dbContext, DashboardDbHelpers db, IClock clock) : IDashboardResumoService
{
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
        var totalAPagar = await CalcularTotalPendenteContasPagarAsync(dataFinal, contaBancariaIds, cancellationToken);
        var totalAReceber = await CalcularTotalPendenteContasReceberAsync(dataFinal, contaBancariaIds, cancellationToken);

        var contasVencidas = await CarregarContasVencidasAsync(dataReferencia, cancellationToken);
        var contasAVencer = await CarregarContasAVencerAsync(dataReferencia, dataFinal, cancellationToken);
        var movimentacoesRecentes = await CarregarMovimentacoesRecentesAsync(dataReferencia, contaBancariaIds, cancellationToken);

        var saldoProjetado = decimal.Round(saldoAtual + totalAReceber - totalAPagar, 2, MidpointRounding.AwayFromZero);

        return new DashboardResumoResponse(
            saldoAtual, totalAPagar, totalAReceber,
            saldoProjetado, saldoProjetado < 0,
            contasVencidas, contasAVencer, movimentacoesRecentes);
    }

    // PRD-07: com filtro de contas bancárias, entram as contas daquela(s) conta(s) e as que ainda não
    // têm conta bancária definida (podem ser pagas por qualquer uma). Os totais incluem as vencidas
    // (sem limite inferior) de propósito: o atraso também sai do saldo projetado.
    private async Task<decimal> CalcularTotalPendenteContasPagarAsync(
        DateOnly dataFinal, IReadOnlyCollection<Guid>? contaBancariaIds, CancellationToken cancellationToken)
    {
        var consulta = db.ContasPagarSemDuplicarFatura()
            .Where(c => c.StatusContaId != StatusConta.LiquidadaId &&
                        c.StatusContaId != StatusConta.CanceladaId &&
                        c.DataVencimento <= dataFinal);
        if (contaBancariaIds is { Count: > 0 })
        {
            var ids = contaBancariaIds.ToArray();
            consulta = consulta.Where(c => c.ContaBancariaId == null || ids.Contains(c.ContaBancariaId.Value));
        }

        return await consulta.SumAsync(c => (decimal?)c.ValorLiquido, cancellationToken) ?? 0m;
    }

    private async Task<decimal> CalcularTotalPendenteContasReceberAsync(
        DateOnly dataFinal, IReadOnlyCollection<Guid>? contaBancariaIds, CancellationToken cancellationToken)
    {
        var consulta = dbContext.ContasReceber.AsNoTracking()
            .Where(c => c.StatusContaId != StatusConta.LiquidadaId &&
                        c.StatusContaId != StatusConta.CanceladaId &&
                        c.DataVencimento <= dataFinal);
        if (contaBancariaIds is { Count: > 0 })
        {
            var ids = contaBancariaIds.ToArray();
            consulta = consulta.Where(c => c.ContaBancariaId == null || ids.Contains(c.ContaBancariaId.Value));
        }

        return await consulta.SumAsync(c => (decimal?)c.ValorLiquido, cancellationToken) ?? 0m;
    }

    private async Task<IReadOnlyList<DashboardContaResumoResponse>> CarregarContasVencidasAsync(
        DateOnly dataReferencia, CancellationToken cancellationToken)
    {
        // Listagem de obrigações (não é soma): a fatura aparece pela conta consolidada quando
        // existe; as compras "Em fatura" ficam de fora, então nada é listado duas vezes.
        var contasPagar = await dbContext.ContasPagar.AsNoTracking()
            .Where(c => c.StatusContaId != StatusConta.LiquidadaId &&
                        c.StatusContaId != StatusConta.CanceladaId &&
                        c.StatusContaId != StatusConta.EmFaturaId &&
                        c.DataVencimento < dataReferencia)
            .OrderBy(c => c.DataVencimento).Take(5)
            .Select(c => new { c.Id, c.Descricao, PessoaId = c.RecebedorId, c.DataVencimento, c.ValorLiquido })
            .ToListAsync(cancellationToken);

        var contasReceber = await dbContext.ContasReceber.AsNoTracking()
            .Where(c => c.StatusContaId != StatusConta.LiquidadaId &&
                        c.StatusContaId != StatusConta.CanceladaId &&
                        c.DataVencimento < dataReferencia)
            .OrderBy(c => c.DataVencimento).Take(5)
            .Select(c => new { c.Id, c.Descricao, PessoaId = c.PagadorId, c.DataVencimento, c.ValorLiquido })
            .ToListAsync(cancellationToken);

        var pessoas = await db.CarregarPessoasAsync(
            contasPagar.Select(c => c.PessoaId).Concat(contasReceber.Select(c => c.PessoaId)).Distinct().ToArray(),
            cancellationToken);

        return contasPagar
            .Select(c => new DashboardContaResumoResponse(c.Id, "ContaPagar", c.Descricao, pessoas.GetValueOrDefault(c.PessoaId, string.Empty), c.DataVencimento, c.ValorLiquido, "VENCIDA", "Vencida"))
            .Concat(contasReceber.Select(c => new DashboardContaResumoResponse(c.Id, "ContaReceber", c.Descricao, pessoas.GetValueOrDefault(c.PessoaId, string.Empty), c.DataVencimento, c.ValorLiquido, "VENCIDA", "Vencida")))
            .OrderBy(c => c.DataVencimento).Take(5).ToList();
    }

    private async Task<IReadOnlyList<DashboardContaResumoResponse>> CarregarContasAVencerAsync(
        DateOnly dataInicial, DateOnly dataFinal, CancellationToken cancellationToken)
    {
        // Listagem de obrigações (não é soma): a fatura aparece pela conta consolidada quando
        // existe; as compras "Em fatura" ficam de fora, então nada é listado duas vezes.
        var contasPagar = await dbContext.ContasPagar.AsNoTracking()
            .Where(c => c.StatusContaId != StatusConta.LiquidadaId &&
                        c.StatusContaId != StatusConta.CanceladaId &&
                        c.StatusContaId != StatusConta.EmFaturaId &&
                        c.DataVencimento >= dataInicial && c.DataVencimento <= dataFinal)
            .OrderBy(c => c.DataVencimento).Take(10)
            .Select(c => new { c.Id, c.Descricao, PessoaId = c.RecebedorId, c.DataVencimento, c.ValorLiquido, c.StatusContaId })
            .ToListAsync(cancellationToken);

        var contasReceber = await dbContext.ContasReceber.AsNoTracking()
            .Where(c => c.StatusContaId != StatusConta.LiquidadaId &&
                        c.StatusContaId != StatusConta.CanceladaId &&
                        c.DataVencimento >= dataInicial && c.DataVencimento <= dataFinal)
            .OrderBy(c => c.DataVencimento).Take(10)
            .Select(c => new { c.Id, c.Descricao, PessoaId = c.PagadorId, c.DataVencimento, c.ValorLiquido, c.StatusContaId })
            .ToListAsync(cancellationToken);

        var pessoas = await db.CarregarPessoasAsync(
            contasPagar.Select(c => c.PessoaId).Concat(contasReceber.Select(c => c.PessoaId)).Distinct().ToArray(),
            cancellationToken);

        return contasPagar
            .Select(c => MapearContaResumo(c.Id, "ContaPagar", c.Descricao, c.PessoaId, c.DataVencimento, c.ValorLiquido, c.StatusContaId, pessoas))
            .Concat(contasReceber.Select(c => MapearContaResumo(c.Id, "ContaReceber", c.Descricao, c.PessoaId, c.DataVencimento, c.ValorLiquido, c.StatusContaId, pessoas)))
            .OrderBy(c => c.DataVencimento).Take(10).ToList();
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

    private static DashboardContaResumoResponse MapearContaResumo(
        Guid id, string tipo, string descricao, Guid pessoaId,
        DateOnly dataVencimento, decimal valor, Guid statusId,
        IReadOnlyDictionary<Guid, string> pessoas)
    {
        var status = DashboardHelpers.StatusContasLookup.GetValueOrDefault(statusId, new StatusContaInfo(string.Empty, string.Empty));
        return new DashboardContaResumoResponse(id, tipo, descricao, pessoas.GetValueOrDefault(pessoaId, string.Empty), dataVencimento, valor, status.Codigo, status.Nome);
    }
}
