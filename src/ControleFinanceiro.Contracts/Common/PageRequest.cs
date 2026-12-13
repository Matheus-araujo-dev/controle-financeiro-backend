namespace ControleFinanceiro.Contracts.Common;

public record PageRequest
{
    /// <summary>
    /// Teto de itens por página em qualquer listagem paginada. Acima disso o pedido é reduzido ao teto
    /// (a resposta informa o <c>PageSize</c> efetivo e o total para o cliente paginar).
    /// </summary>
    public const int MaxPageSize = 1000;

    public const int DefaultPageSize = 20;

    public int Page { get; init; } = 1;
    public int PageSize { get; init; } = DefaultPageSize;
    public string? SortBy { get; init; }
    public SortDirection SortDirection { get; init; } = SortDirection.Asc;

    public int NormalizedPage => Normalizar(Page, PageSize).Pagina;
    public int NormalizedPageSize => Normalizar(Page, PageSize).Tamanho;

    public static (int Pagina, int Tamanho) Normalizar(int page, int pageSize)
        => (page < 1 ? 1 : page, pageSize < 1 ? DefaultPageSize : Math.Min(pageSize, MaxPageSize));
}
