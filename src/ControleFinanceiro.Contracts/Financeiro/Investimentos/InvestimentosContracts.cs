namespace ControleFinanceiro.Contracts.Financeiro.Investimentos;

/// <summary>Tipo do investimento no contrato da API (mesmos valores do domínio; ARQ-17).</summary>
public enum TipoInvestimento
{
    RendaFixa = 1,
    RendaVariavel = 2,
    FundoImobiliario = 3,
    Criptomoeda = 4,
    Outro = 5
}

/// <summary>Liquidez do investimento no contrato da API (mesmos valores do domínio; ARQ-17).</summary>
public enum LiquidezInvestimento
{
    Diaria = 1,
    Vencimento = 2,
    Iliquido = 3
}

public record CriarInvestimentoRequest(
    string Nome,
    string? Emissor,
    TipoInvestimento Tipo,
    LiquidezInvestimento Liquidez,
    decimal ValorInvestido,
    DateOnly DataAplicacao,
    DateOnly? DataVencimento,
    decimal? TaxaAnual,
    Guid ContaBancariaVinculadaId);

public record AtualizarInvestimentoRequest(
    string Nome,
    string? Emissor,
    TipoInvestimento Tipo,
    LiquidezInvestimento Liquidez,
    DateOnly? DataVencimento,
    decimal? TaxaAnual);

public record AtualizarValorAtualRequest(decimal ValorAtual);

public record EncerrarInvestimentoRequest(decimal ValorResgate);

public record InvestimentoResumoResponse(
    Guid Id,
    string Nome,
    string? Emissor,
    TipoInvestimento Tipo,
    string TipoLabel,
    LiquidezInvestimento Liquidez,
    string LiquidezLabel,
    decimal ValorInvestido,
    decimal ValorAtual,
    decimal Rendimento,
    decimal RendimentoPercent,
    DateOnly DataAplicacao,
    DateOnly? DataVencimento,
    decimal? TaxaAnual,
    Guid ContaBancariaVinculadaId,
    string ContaBancariaNome,
    bool Encerrado,
    DateTime CreatedAtUtc);

public record InvestimentoListQuery(
    int Page = 1,
    int PageSize = 20,
    string? Search = null,
    TipoInvestimento? Tipo = null,
    bool? Encerrado = null,
    Guid? ContaBancariaVinculadaId = null);

public record InvestimentoListResponse(
    IReadOnlyList<InvestimentoResumoResponse> Items,
    int Page,
    int PageSize,
    int TotalItems,
    int TotalPages);

public record IndicadoresBcbResponse(
    decimal? SelicAnual,
    decimal? CdiAnual,
    decimal? IpcaAcumulado12m,
    DateTime? AtualizadoEm);
