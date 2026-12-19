using ControleFinanceiro.Contracts.Filters;

namespace ControleFinanceiro.Contracts.Financeiro.Faturas;

public sealed record FaturaListQueryRequest : ListQueryRequest
{
    public Guid? CartaoId { get; init; }

    public IReadOnlyCollection<Guid>? CartaoIds { get; init; }

    public string? Competencia { get; init; }

    public IReadOnlyCollection<string>? Competencias { get; init; }

    public string? StatusCodigo { get; init; }

    public IReadOnlyCollection<string>? StatusCodigos { get; init; }

    public DateOnly? DataVencimentoInicial { get; init; }

    public DateOnly? DataVencimentoFinal { get; init; }

    public DateOnly? DataFechamentoInicial { get; init; }

    public DateOnly? DataFechamentoFinal { get; init; }
}

/// <summary>Fechamento da fatura; <c>CodigoPagamento</c> opcional (linha digitável, código de barras ou Pix copia e cola).</summary>
public sealed record FecharFaturaRequest(string? CodigoPagamento = null);

/// <summary>Define o código de pagamento da fatura fechada ou paga; nulo ou vazio remove.</summary>
public sealed record DefinirCodigoPagamentoFaturaRequest(string? CodigoPagamento);

public sealed record PagarFaturaRequest(
    DateOnly DataPagamento,
    Guid ContaBancariaPagamentoId,
    string? Observacao);

/// <summary>
/// <c>ValorTotal</c> é o valor da fatura: o total do documento importado (<c>ValorDocumento</c>) quando
/// há um, senão a soma dos itens. <c>ValorConferido</c> é sempre a soma dos itens lançados.
/// </summary>
/// <summary>
/// Fatura na listagem. <c>CodigoPagamento</c>/<c>TipoCodigoPagamento</c> (PIX_COPIA_E_COLA, CHAVE_PIX,
/// BOLETO_BANCARIO, BOLETO_ARRECADACAO): código para pagar a fatura. <c>ContaPagarFaturaId</c>: conta a pagar
/// consolidada gerada no fechamento (só quando o cartão tem recebedor e forma de pagamento padrão da fatura).
/// </summary>
public sealed record FaturaResumoResponse(
    Guid Id,
    Guid CartaoId,
    string CartaoNome,
    string Competencia,
    DateOnly DataFechamento,
    DateOnly DataVencimento,
    decimal ValorTotal,
    DateOnly? DataPagamento,
    string StatusCodigo,
    string StatusNome,
    int QuantidadeItens,
    decimal ValorConferido,
    decimal? ValorDocumento,
    string? CodigoPagamento = null,
    string? TipoCodigoPagamento = null,
    string? TipoCodigoPagamentoDescricao = null,
    Guid? ContaPagarFaturaId = null);

public sealed record FaturaAgrupamentoResumoResponse(
    string Chave,
    string Label,
    int QuantidadeFaturas,
    decimal ValorTotal);

public sealed record FaturaListSummaryResponse(
    int TotalRegistros,
    decimal ValorTotal,
    IReadOnlyCollection<FaturaAgrupamentoResumoResponse> PorCartao,
    IReadOnlyCollection<FaturaAgrupamentoResumoResponse> PorCompetencia);

public sealed record FaturaListResponse(
    IReadOnlyCollection<FaturaResumoResponse> Items,
    int Page,
    int PageSize,
    int TotalItems,
    int TotalPages,
    FaturaListSummaryResponse Summary);

public sealed record FaturaItensQueryRequest : ListQueryRequest
{
    public Guid? PagadorId { get; init; }

    public IReadOnlyCollection<Guid>? PagadorIds { get; init; }

    public IReadOnlyCollection<Guid>? RecebedorIds { get; init; }

    /// <summary>Contém (sem diferenciar maiúsculas nem acentos) na descrição do item.</summary>
    public string? Descricao { get; init; }

    /// <summary>Data da compra (inclusive).</summary>
    public DateOnly? DataInicial { get; init; }

    public DateOnly? DataFinal { get; init; }

    public decimal? ValorMinimo { get; init; }

    public decimal? ValorMaximo { get; init; }

    public bool? GerouReembolso { get; init; }

    /// <summary>true: parcela de compra parcelada (mais de uma parcela); false: compra à vista.</summary>
    public bool? Parcelado { get; init; }

    /// <summary>true: compra gerada por/ligada a uma regra de recorrência.</summary>
    public bool? EhRecorrente { get; init; }
}

public sealed record FaturaItemResponse(
    Guid ContaPagarId,
    string Descricao,
    string RecebedorNome,
    string? PagadorNome,
    DateOnly DataCompra,
    decimal ValorLiquido,
    string StatusCodigo,
    int NumeroParcela,
    int QuantidadeParcelas,
    bool EhEstorno = false,
    bool GerouReembolso = false,
    IReadOnlyList<Guid>? ReembolsoContaReceberIds = null,
    bool EhRecorrente = false,
    Guid? RecebedorId = null,
    Guid? PagadorId = null)
{
    /// <summary>Primeira conta a receber ativa do reembolso gerado por este item (atalho para a tela).</summary>
    public Guid? ReembolsoContaReceberId => ReembolsoContaReceberIds is { Count: > 0 } ids ? ids[0] : null;
}

public sealed record FaturaItensResponse(
    IReadOnlyCollection<FaturaItemResponse> Items,
    int Page,
    int PageSize,
    int TotalItems,
    int TotalPages);

public sealed record FaturaDetalheResponse(
    Guid Id,
    Guid CartaoId,
    string CartaoNome,
    string Competencia,
    DateOnly DataFechamento,
    DateOnly DataVencimento,
    decimal ValorTotal,
    DateOnly? DataPagamento,
    Guid? ContaBancariaPagamentoId,
    string? ContaBancariaPagamentoNome,
    string StatusCodigo,
    string StatusNome,
    string? Observacao,
    IReadOnlyCollection<FaturaItemResponse> Itens,
    DateTime CreatedAtUtc,
    DateTime UpdatedAtUtc,
    decimal ValorConferido,
    decimal? ValorDocumento,
    string? CodigoPagamento = null,
    string? TipoCodigoPagamento = null,
    string? TipoCodigoPagamentoDescricao = null,
    Guid? ContaPagarFaturaId = null);
