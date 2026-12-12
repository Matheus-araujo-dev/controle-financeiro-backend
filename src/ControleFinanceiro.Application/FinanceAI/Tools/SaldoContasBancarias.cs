using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Domain.Financeiro;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Application.FinanceAI.Tools;

/// <summary>
/// Saldo realizado das contas bancárias ativas, numa única regra para as ferramentas do agente
/// (CC-05): saldo inicial + movimentações realizadas não canceladas entre a data do saldo inicial e
/// a data de corte.
/// </summary>
internal static class SaldoContasBancarias
{
    internal sealed record SaldoConta(Guid Id, string Nome, decimal Saldo);

    public static async Task<IReadOnlyList<SaldoConta>> PorContaAsync(IAppDbContext db, DateOnly ate, CancellationToken cancellationToken)
    {
        var contas = await db.ContasBancarias
            .AsNoTracking()
            .Where(c => c.Ativo)
            .Select(c => new { c.Id, c.Nome, c.SaldoInicial })
            .ToListAsync(cancellationToken);

        var contaIds = contas.Select(c => c.Id).ToList();

        var movimentadoPorConta = await (
            from m in db.MovimentacoesFinanceiras.AsNoTracking()
            join c in db.ContasBancarias.AsNoTracking() on m.ContaBancariaId equals c.Id
            where m.ContaBancariaId != null
                && contaIds.Contains(m.ContaBancariaId!.Value)
                && m.Natureza == NaturezaMovimentacao.Realizada
                && m.StatusMovimentacaoId != StatusMovimentacao.CanceladaId
                && m.DataMovimentacao <= ate
                && m.DataMovimentacao >= c.DataSaldoInicial
            group m by m.ContaBancariaId!.Value into g
            select new { ContaBancariaId = g.Key, Saldo = g.Sum(m => m.Tipo == TipoMovimentacao.Entrada ? m.Valor : -m.Valor) })
            .ToDictionaryAsync(x => x.ContaBancariaId, x => x.Saldo, cancellationToken);

        return contas
            .Select(c => new SaldoConta(
                c.Id,
                c.Nome,
                decimal.Round(c.SaldoInicial + movimentadoPorConta.GetValueOrDefault(c.Id), 2, MidpointRounding.AwayFromZero)))
            .ToList();
    }

    public static async Task<decimal> TotalAsync(IAppDbContext db, DateOnly ate, CancellationToken cancellationToken) =>
        (await PorContaAsync(db, ate, cancellationToken)).Sum(c => c.Saldo);
}
