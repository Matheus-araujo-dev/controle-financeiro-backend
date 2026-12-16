using ControleFinanceiro.Contracts.Filters;

namespace ControleFinanceiro.Contracts.Financeiro.Movimentacoes;

public enum TipoMovimentacaoResponse
{
    Entrada = 1,
    Saida = 2
}

public enum NaturezaMovimentacaoResponse
{
    Prevista = 1,
    Realizada = 2,
    Economica = 3
}

public sealed record MovimentacaoListQueryRequest : ListQueryRequest
{
    public Guid? ContaBancariaId { get; init; }

    public string? ContaBancariaIds { get; init; }

    public string? ResponsavelIds { get; init; }

    public string? PessoaIds { get; init; }

    public string? StatusCodigo { get; init; }

    public TipoMovimentacaoResponse? Tipo { get; init; }

    public NaturezaMovimentacaoResponse? Natureza { get; init; }

    public DateOnly? DataInicial { get; init; }

    public DateOnly? DataFinal { get; init; }
}
public sealed record MovimentacaoResumoResponse(
    Guid Id,
    DateOnly DataMovimentacao,
    TipoMovimentacaoResponse Tipo,
    NaturezaMovimentacaoResponse Natureza,
    string StatusCodigo,
    string StatusNome,
    decimal Valor,
    Guid? ContaBancariaId,
    string? ContaBancariaNome,
    Guid? ContaPagarId,
    Guid? ContaReceberId,
    Guid? FaturaCartaoId,
    string? Observacao,
    string? ResponsavelNome,
    /// <summary>Pessoa responsável (pagador da conta a pagar, recebedor da conta a receber ou, em transferência, responsável da conta da perna).</summary>
    Guid? ResponsavelId = null,
    /// <summary>Transferência entre contas à qual a movimentação pertence (null quando não é transferência).</summary>
    Guid? TransferenciaId = null);

public sealed record MovimentacaoListSummaryResponse(
    int TotalRegistros,
    decimal TotalEntradas,
    decimal TotalSaidas,
    decimal SaldoLiquido,
    /// <summary>Totais por conta bancária sobre todos os registros filtrados (inclui transferências).</summary>
    IReadOnlyCollection<MovimentacaoResumoContaBancariaResponse>? PorContaBancaria = null);

public sealed record MovimentacaoResumoContaBancariaResponse(
    Guid? ContaBancariaId,
    string? ContaBancariaNome,
    int TotalRegistros,
    decimal TotalEntradas,
    decimal TotalSaidas,
    decimal Saldo);

public sealed record MovimentacaoListResponse(
    IReadOnlyCollection<MovimentacaoResumoResponse> Items,
    int Page,
    int PageSize,
    int TotalItems,
    int TotalPages,
    MovimentacaoListSummaryResponse Summary);

public sealed record MovimentacaoDetalheResponse(
    Guid Id,
    DateOnly DataMovimentacao,
    TipoMovimentacaoResponse Tipo,
    NaturezaMovimentacaoResponse Natureza,
    string StatusCodigo,
    string StatusNome,
    decimal Valor,
    Guid? ContaBancariaId,
    string? ContaBancariaNome,
    Guid? ContaPagarId,
    Guid? ContaReceberId,
    Guid? FaturaCartaoId,
    string? Observacao,
    DateTime CreatedAtUtc,
    DateTime UpdatedAtUtc,
    /// <summary>Transferência entre contas à qual a movimentação pertence (null quando não é transferência).</summary>
    Guid? TransferenciaId = null,
    /// <summary>true quando é transferência não cancelada, não conciliada e com competência aberta (pode ser editada).</summary>
    bool PodeEditar = false)
{
    /// <summary>Responsável: pagador/recebedor do lançamento ou, em transferência, responsável da conta (saída → origem; entrada → destino).</summary>
    public Guid? ResponsavelId { get; init; }

    public string? ResponsavelNome { get; init; }

    /// <summary>Transferência: conta de origem.</summary>
    public Guid? ContaBancariaOrigemId { get; init; }

    public string? ContaBancariaOrigemNome { get; init; }

    /// <summary>Transferência: conta de destino.</summary>
    public Guid? ContaBancariaDestinoId { get; init; }

    public string? ContaBancariaDestinoNome { get; init; }

    /// <summary>Transferência: a outra perna (movimentação vinculada).</summary>
    public Guid? MovimentacaoVinculadaId { get; init; }

    public TipoMovimentacaoResponse? MovimentacaoVinculadaTipo { get; init; }

    public string? MovimentacaoVinculadaContaBancariaNome { get; init; }
}

/// <summary>Edição de uma transferência entre contas a partir de qualquer uma das duas movimentações (saída ou entrada).</summary>
public sealed record EditarTransferenciaRequest(
    DateOnly Data,
    decimal Valor,
    Guid ContaBancariaOrigemId,
    Guid ContaBancariaDestinoId,
    string? Observacao);
