using ControleFinanceiro.Contracts.Filters;

namespace ControleFinanceiro.Contracts.Cadastros.Pessoas;

public enum PessoaTipo
{
    Fisica = 1,
    Juridica = 2
}

/// <summary>Situação da pessoa: Cadastrada (permanente), Avulsa (criada por nome num lançamento) ou Arquivada.</summary>
public enum PessoaStatus
{
    Cadastrada = 1,
    Avulsa = 2,
    Arquivada = 3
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

    /// <summary>Filtro multi-select por situação (Cadastrada, Avulsa, Arquivada).</summary>
    public IReadOnlyList<PessoaStatus>? Status { get; init; }

    /// <summary>
    /// false esconde as avulsas (lista do cadastro); omitido mantém o comportamento antigo (todas).
    /// Filtrar por Status=Avulsa sempre as inclui.
    /// </summary>
    public bool? IncluirAvulsas { get; init; }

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
    int Juridicas,
    int Avulsas = 0);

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
    Guid? ContaGerencialReceitaId = null,
    PessoaStatus Status = PessoaStatus.Cadastrada,
    PessoaChavePixResponse? ChavePixPadrao = null,
    string? ContaGerencialDespesaNome = null,
    string? ContaGerencialReceitaNome = null);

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
    Guid? ContaGerencialReceitaId = null,
    PessoaStatus Status = PessoaStatus.Cadastrada);

/// <summary>Usar um nome como pessoa avulsa: reaproveita a pessoa de mesmo nome (sem diferença de maiúsculas/acentos/espaços) ou cria uma avulsa.</summary>
public sealed record UsarPessoaAvulsaRequest(
    string Nome,
    bool ComoPagador = false,
    bool ComoRecebedor = true,
    PessoaTipo? TipoPessoa = null);

public sealed record PessoaAvulsaResponse(
    Guid Id,
    string Nome,
    PessoaStatus Status,
    bool Criada);

public sealed record MesclarPessoaRequest(Guid DestinoId);

/// <summary>
/// O que a junção move da origem (avulsa ou cadastrada duplicada) para a pessoa de destino. Com
/// Simulado=true é a prévia: Referencias lista cada tabela/coluna encontrada e Conflitos o que será
/// descartado (fica o do destino) ou o que impede a junção (Bloqueia).
/// </summary>
public sealed record MesclagemPessoaResponse(
    Guid OrigemId,
    string OrigemNome,
    Guid DestinoId,
    string DestinoNome,
    bool Simulado,
    int ContasPagar,
    int ContasReceber,
    int Participacoes,
    int Recorrencias,
    int Planos,
    int ComprasPlanejadas,
    int ItensWhatsapp,
    int CategoriasMembroPadrao,
    int CartoesPadrao,
    int ItensConciliacao,
    int MemoriasEstabelecimento,
    int ChavesPix,
    int Total)
{
    public int ContasBancarias { get; init; }
    public int ReembolsosRecorrentes { get; init; }
    public PessoaStatus OrigemStatus { get; init; }
    public IReadOnlyList<ReferenciaPessoaResponse> Referencias { get; init; } = [];
    public IReadOnlyList<ConflitoMesclagemPessoaResponse> Conflitos { get; init; } = [];
}

/// <summary>Referências à pessoa numa tabela/coluna (Rotulo é o texto para a tela).</summary>
public sealed record ReferenciaPessoaResponse(string Tabela, string Campo, string Rotulo, int Quantidade);

/// <summary>Conflito da junção. Bloqueia=false: resolvido mantendo o do destino (o da origem é descartado).</summary>
public sealed record ConflitoMesclagemPessoaResponse(string Tipo, string Descricao, bool Bloqueia);

/// <summary>Avulsa usada com frequência (3+ contas em 90 dias) e ainda não promovida.</summary>
public sealed record SugestaoPromocaoPessoaResponse(
    Guid Id,
    string Nome,
    int ContasUltimos90Dias,
    int TotalContas);

/// <summary>Pessoa sem uso recente que pode ser arquivada (revisão em lote).</summary>
public sealed record PessoaInativaCandidataResponse(
    Guid Id,
    string Nome,
    PessoaStatus Status,
    DateOnly? UltimaContaEm,
    int TotalContas);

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
