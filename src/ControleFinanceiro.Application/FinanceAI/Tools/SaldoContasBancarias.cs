using ControleFinanceiro.Application.Cadastros.ContasBancarias;
using ControleFinanceiro.Application.Common.Persistence;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Application.FinanceAI.Tools;

/// <summary>
/// Saldo realizado das contas bancárias ativas, numa única regra para as ferramentas do agente
/// (CC-05). O cálculo é o de <see cref="SaldoContaBancariaRegra"/>, o mesmo da tela.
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

        var movimentadoPorConta = await SaldoContaBancariaRegra.MovimentadoPorContaAsync(
            db, contas.Select(c => c.Id).ToList(), ate, cancellationToken);

        return contas
            .Select(c => new SaldoConta(c.Id, c.Nome, SaldoContaBancariaRegra.SaldoAtual(c.SaldoInicial, movimentadoPorConta.GetValueOrDefault(c.Id))))
            .ToList();
    }

    public static async Task<decimal> TotalAsync(IAppDbContext db, DateOnly ate, CancellationToken cancellationToken) =>
        (await PorContaAsync(db, ate, cancellationToken)).Sum(c => c.Saldo);
}
