namespace ControleFinanceiro.Contracts.Financeiro.Common;

public sealed record RateioRequest(Guid ContaGerencialId, decimal Valor);

public sealed record RateioResponse(
    Guid Id,
    Guid ContaGerencialId,
    string? ContaGerencialCodigo,
    string ContaGerencialDescricao,
    decimal Valor,
    decimal? Percentual);

/// <summary>
/// Correção só da categoria (rateio por conta gerencial) de uma conta a pagar/receber. Aceita conta
/// liquidada, item de fatura fechada/paga e mês fechado; a soma deve fechar o valor líquido.
/// </summary>
public sealed record AlterarCategoriaLancamentoRequest(IReadOnlyCollection<RateioRequest> Rateios);
