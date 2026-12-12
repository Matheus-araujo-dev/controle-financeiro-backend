using System.Linq.Expressions;
using ControleFinanceiro.Domain.Financeiro;

namespace ControleFinanceiro.Application.Financeiro.Faturas;

/// <summary>
/// Regra única para não contar a mesma despesa de cartão duas vezes (INT-16). A despesa é sempre a
/// compra — os itens da fatura (<c>CartaoId</c> preenchido), com a data, o responsável e o rateio
/// gerencial de cada compra. A conta consolidada da fatura (<c>CartaoId</c> nulo e
/// <c>FaturaCartaoId</c> preenchido, criada ao fechar a fatura ou na aprovação de importação) é só o
/// instrumento de pagamento: fica fora de toda soma, série ou projeção de despesa. O desembolso
/// realizado aparece pelas movimentações financeiras do pagamento.
/// </summary>
public static class DespesaCartao
{
    public static readonly Expression<Func<ContaPagar, bool>> NaoEhContaConsolidadaDeFatura =
        conta => conta.CartaoId != null || conta.FaturaCartaoId == null;

    public static IQueryable<ContaPagar> SemContaConsolidadaDeFatura(this IQueryable<ContaPagar> contas) =>
        contas.Where(NaoEhContaConsolidadaDeFatura);
}
