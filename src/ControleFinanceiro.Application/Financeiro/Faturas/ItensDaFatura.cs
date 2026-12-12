using ControleFinanceiro.Domain.Cadastros.Cartoes;
using ControleFinanceiro.Domain.Financeiro;

namespace ControleFinanceiro.Application.Financeiro.Faturas;

/// <summary>
/// Regra única "quais compras pertencem à fatura (cartão, competência)" (INT-06). A fonte de verdade
/// é o vencimento gravado na compra: a criação de toda compra de cartão (tela, parcelamento,
/// recorrência, importação, agente) grava o vencimento da fatura a que ela pertence — já resolvendo
/// <c>ForcarProximaFatura</c>, data da compra e vencimento informado — e a competência de um
/// vencimento é a de <see cref="FaturaCartaoCompetencia.CalcularPorDataVencimento"/>, que depende só
/// do mês. Por isso o filtro é um intervalo de vencimentos resolvido no banco, sem reinferir a
/// competência pela emissão ou pela data da compra. Sincronização, listagem, contagem, pagamento,
/// estorno e liquidação pela conta da fatura usam este filtro.
/// </summary>
public static class ItensDaFatura
{
    /// <summary>Compras do cartão (inclusive canceladas) cujo vencimento cai na competência.</summary>
    public static IQueryable<ContaPagar> DaCompetencia(
        this IQueryable<ContaPagar> contas,
        Guid cartaoId,
        string competencia,
        int diaFechamentoFatura,
        int diaVencimentoFatura)
    {
        var (inicio, fim) = FaturaCartaoCompetencia.IntervaloDeVencimentos(competencia, diaFechamentoFatura, diaVencimentoFatura);
        return contas.Where(x => x.CartaoId == cartaoId && x.DataVencimento >= inicio && x.DataVencimento <= fim);
    }

    /// <summary>Compras não canceladas que compõem a fatura (total, pagamento, estorno, liquidação).</summary>
    public static IQueryable<ContaPagar> ItensAtivos(this IQueryable<ContaPagar> contas, FaturaCartao fatura, Cartao cartao)
    {
        if (fatura.CartaoId != cartao.Id)
        {
            throw new ArgumentException("O cartão não é o da fatura.", nameof(cartao));
        }

        return contas
            .DaCompetencia(fatura.CartaoId, fatura.Competencia, cartao.DiaFechamentoFatura, cartao.DiaVencimentoFatura)
            .Where(x => x.StatusContaId != StatusConta.CanceladaId);
    }

    /// <summary>Competência da fatura a que a compra pertence, pela mesma regra do filtro.</summary>
    public static string CompetenciaDaCompra(DateOnly dataVencimento, Cartao cartao) =>
        FaturaCartaoCompetencia.CalcularPorDataVencimento(dataVencimento, cartao.DiaFechamentoFatura, cartao.DiaVencimentoFatura).Competencia;
}
