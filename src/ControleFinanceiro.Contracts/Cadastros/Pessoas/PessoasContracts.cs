using ControleFinanceiro.Contracts.Filters;

namespace ControleFinanceiro.Contracts.Cadastros.Pessoas;

public enum PessoaTipo
{
    Fisica = 1,
    Juridica = 2
}

public enum PessoaChavePixTipo
{
    CpfCnpj = 1,
    Email = 2,
    Telefone = 3,
    Aleatoria = 4
}

public sealed record PessoaListQueryRequest : ListQueryRequest
{
    /// <summary>Filtro de tipo único (mantido por compatibilidade). Prefira <see cref="TiposPessoa"/>.</summary>
    public PessoaTipo? TipoPessoa { get; init; }

    /// <summary>Filtro multi-select por tipo de pessoa.</summary>
    public IReadOnlyList<PessoaTipo>? TiposPessoa { get; init; }

    public bool? Ativo { get; init; }

    public bool? EhPagador { get; init; }

    public bool? EhRecebedor { get; init; }

    /// <summary>Filtro por documento (CPF/CNPJ), busca parcial.</summary>
    public string? Documento { get; init; }

    /// <summary>Filtro por e-mail, busca parcial.</summary>
    public string? Email { get; init; }

    /// <summary>Filtro por telefone, busca parcial.</summary>
    public string? Telefone { get; init; }
}

public sealed record PessoaListSummaryResponse(
    int Total,
    int Ativos,
    int Inativos,
    int Fisicas,
    int Juridicas);

public sealed record PessoaListResponse(
    IReadOnlyCollection<PessoaResumoResponse> Items,
    int Page,
    int PageSize,
    int TotalItems,
    int TotalPages,
    PessoaListSummaryResponse Summary);

public sealed record CriarPessoaRequest(
    string Nome,
    PessoaTipo TipoPessoa,
    string? CpfCnpj,
    string? Email,
    string? Telefone,
    string? Observacao,
    IReadOnlyCollection<PessoaChavePixRequest>? ChavesPix,
    bool EhPagador = true,
    bool EhRecebedor = true,
    Guid? ContaGerencialDespesaId = null,
    Guid? ContaGerencialReceitaId = null);

public sealed record AtualizarPessoaRequest(
    string Nome,
    PessoaTipo TipoPessoa,
    string? CpfCnpj,
    string? Email,
    string? Telefone,
    string? Observacao,
    IReadOnlyCollection<PessoaChavePixRequest>? ChavesPix,
    bool EhPagador = true,
    bool EhRecebedor = true,
    Guid? ContaGerencialDespesaId = null,
    Guid? ContaGerencialReceitaId = null);

public sealed record PessoaChavePixRequest(
    PessoaChavePixTipo Tipo,
    string Chave,
    /// <summary>Chave usada como código de pagamento das contas a pagar sem código próprio (no máximo uma).</summary>
    bool Padrao = false);

public sealed record PessoaChavePixResponse(
    PessoaChavePixTipo Tipo,
    string Chave,
    bool Padrao = false);

public sealed record PessoaResumoResponse(
    Guid Id,
    string Nome,
    PessoaTipo TipoPessoa,
    string? CpfCnpj,
    string? Email,
    string? Telefone,
    bool Ativo,
    bool EhPagador = true,
    bool EhRecebedor = true,
    Guid? ContaGerencialDespesaId = null,
    Guid? ContaGerencialReceitaId = null);

public sealed record PessoaDetalheResponse(
    Guid Id,
    string Nome,
    PessoaTipo TipoPessoa,
    string? CpfCnpj,
    string? Email,
    string? Telefone,
    string? Observacao,
    IReadOnlyCollection<PessoaChavePixResponse> ChavesPix,
    bool Ativo,
    DateTime CreatedAtUtc,
    DateTime UpdatedAtUtc,
    bool EhPagador = true,
    bool EhRecebedor = true,
    Guid? ContaGerencialDespesaId = null,
    Guid? ContaGerencialReceitaId = null);

public sealed record PessoaResumoFinanceiroResponse(
    Guid PessoaId,
    string Nome,
    decimal TotalAPagarPendente,
    decimal TotalPago,
    decimal TotalAPagarVencido,
    int QuantidadeContasPagar,
    decimal TotalAReceberPendente,
    decimal TotalRecebido,
    decimal TotalAReceberVencido,
    int QuantidadeContasReceber,
    decimal ReembolsoPendente,
    IReadOnlyCollection<PessoaContaResumoResponse> ContasRecentes,
    /// <summary>
    /// O que a pessoa deve: contas a pagar e a receber em que ela é a pagadora (API-13 do frontend).
    /// Os campos TotalAPagar*/TotalAReceber* acima seguem a visão antiga (uma direção só).
    /// </summary>
    PessoaResumoDirecaoResponse? APagar = null,
    /// <summary>O que a pessoa tem a receber: contas a pagar e a receber em que ela é a recebedora.</summary>
    PessoaResumoDirecaoResponse? AReceber = null);

public sealed record PessoaResumoDirecaoResponse(
    decimal Pendente,
    decimal Liquidado,
    decimal Vencido,
    int Quantidade);

public sealed record PessoaContaResumoResponse(
    Guid Id,
    string Tipo,
    string Descricao,
    DateOnly DataVencimento,
    decimal Valor,
    string Status,
    /// <summary>"APagar" quando a pessoa é a pagadora da conta; "AReceber" quando é a recebedora.</summary>
    string? Direcao = null);
