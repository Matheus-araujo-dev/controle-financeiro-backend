namespace ControleFinanceiro.Contracts.Financeiro.Common;

/// <summary>
/// Liquidação em lote: cada conta é paga pelo saldo em aberto, na data e conta bancária informadas.
/// Cada item é uma transação própria — a falha de um não desfaz os demais.
/// </summary>
public sealed record LiquidarContasLoteRequest(
    IReadOnlyCollection<Guid> Ids,
    DateOnly DataLiquidacao,
    Guid ContaBancariaId,
    Guid? FormaPagamentoId = null);

public sealed record LiquidacaoLoteItemResponse(
    Guid Id,
    bool Sucesso,
    string? StatusCodigo,
    decimal? ValorLiquidado,
    string? Erro);

public sealed record LiquidacaoLoteResponse(
    int Total,
    int Liquidadas,
    int Falhas,
    IReadOnlyCollection<LiquidacaoLoteItemResponse> Itens);
