using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Domain.Financeiro;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Application.Cadastros.ContasBancarias;

/// <summary>
/// Regra única do saldo de conta bancária, usada pela tela/API (<see cref="ContaBancariaAppService"/>)
/// e pelas ferramentas do agente (buscar_saldo_atual, resumo mensal, fluxo de caixa): saldo inicial +
/// entradas - saídas das movimentações Realizadas não canceladas, da data do saldo inicial até a data de
/// corte (R2-BE-23: movimentação com data futura não compõe o saldo atual).
/// </summary>
public static class SaldoContaBancariaRegra
{
    public static async Task<Dictionary<Guid, decimal>> MovimentadoPorContaAsync(
        IAppDbContext db,
        IReadOnlyCollection<Guid> contaIds,
        DateOnly ate,
        CancellationToken cancellationToken)
    {
        if (contaIds.Count == 0)
            return [];

        return await (
            from movimento in db.MovimentacoesFinanceiras.AsNoTracking()
            join conta in db.ContasBancarias.AsNoTracking() on movimento.ContaBancariaId equals conta.Id
            where movimento.ContaBancariaId.HasValue
                  && contaIds.Contains(movimento.ContaBancariaId.Value)
                  && movimento.Natureza == NaturezaMovimentacao.Realizada
                  && movimento.StatusMovimentacaoId != StatusMovimentacao.CanceladaId
                  && movimento.DataMovimentacao >= conta.DataSaldoInicial
                  && movimento.DataMovimentacao <= ate
            group movimento by movimento.ContaBancariaId!.Value into porConta
            select new
            {
                ContaBancariaId = porConta.Key,
                Valor = porConta.Sum(m => m.Tipo == TipoMovimentacao.Entrada ? m.Valor : -m.Valor)
            })
            .ToDictionaryAsync(x => x.ContaBancariaId, x => x.Valor, cancellationToken);
    }

    public static decimal SaldoAtual(decimal saldoInicial, decimal movimentado) =>
        decimal.Round(saldoInicial + movimentado, 2, MidpointRounding.AwayFromZero);
}
