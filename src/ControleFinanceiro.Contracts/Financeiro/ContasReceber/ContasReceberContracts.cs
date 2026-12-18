using ControleFinanceiro.Contracts.Filters;
using ControleFinanceiro.Contracts.Financeiro.Common;
using ControleFinanceiro.Contracts.Financeiro.ContasPagar;
using ControleFinanceiro.Contracts.Financeiro.Reembolsos;

namespace ControleFinanceiro.Contracts.Financeiro.ContasReceber;

public sealed record ContaReceberListQueryRequest : ListQueryRequest
{
    public string? NumeroDocumento { get; init; }

    public string? Descricao { get; init; }

    public Guid? PagadorId { get; init; }

    public IReadOnlyCollection<Guid>? PagadorIds { get; init; }

    public Guid? FormaPagamentoId { get; init; }

    public IReadOnlyCollection<Guid>? FormaPagamentoIds { get; init; }

    public IReadOnlyCollection<Guid>? RecebedorIds { get; init; }

    public string? StatusCodigo { get; init; }

    public IReadOnlyCollection<string>? StatusCodigos { get; init; }

    public DateOnly? DataEmissaoInicial { get; init; }

    public DateOnly? DataEmissaoFinal { get; init; }

    public DateOnly? DataVencimentoInicial { get; init; }

    public DateOnly? DataVencimentoFinal { get; init; }

    public decimal? ValorMinimo { get; init; }

    public decimal? ValorMaximo { get; init; }

    public bool? EhRecorrente { get; init; }

    /// <summary>true = só parceladas (mais de uma parcela); false = só à vista.</summary>
    public bool? EhParcelado { get; init; }

    /// <summary>Filtro parcial (sem diferenciar maiúsculas) pelo nome do pagador.</summary>
    public string? PagadorNome { get; init; }

    /// <summary>Filtro parcial pelo nome do recebedor (membro responsável).</summary>
    public string? RecebedorNome { get; init; }

    /// <summary>Filtro parcial pelo nome da forma de pagamento.</summary>
    public string? FormaPagamentoNome { get; init; }

    public IReadOnlyCollection<Guid>? ContaGerencialIds { get; init; }

    /// <summary>Filtro parcial pela categoria (conta gerencial de algum rateio).</summary>
    public string? ContaGerencialNome { get; init; }
}

public sealed record CriarContaReceberRequest(
    string? NumeroDocumento,
    DateOnly DataEmissao,
    Guid? RecebedorId,
    Guid PagadorId,
    DateOnly DataVencimento,
    Guid FormaPagamentoId,
    Guid? CartaoId,
    Guid? ContaBancariaId,
    DateOnly? DataLiquidacao,
    decimal ValorOriginal,
    decimal ValorDesconto,
    decimal ValorJuros,
    decimal ValorMulta,
    int QuantidadeParcelas,
    string Descricao,
    string? Observacao,
    IReadOnlyCollection<RateioRequest> Rateios,
    RecorrenciaConfigRequest? Recorrencia,
    Guid? ContaVinculadaOrigemId = null,
    /// <summary>Quando informado com 2+ ids, cria uma conta por pagador. Se ValoresPorPagador tiver o mesmo comprimento, usa valores customizados; caso contrário divide igualmente.</summary>
    IReadOnlyList<Guid>? PagadoresAdicionaisIds = null,
    IReadOnlyList<decimal>? ValoresPorPagador = null,
    /// <summary>Com 2+ pessoas: uma conta por pessoa (padrão) ou uma conta única com cotas (principal = RecebedorId).</summary>
    ModoDivisaoConta? ModoDivisao = null,
    /// <summary>Confirma a criação mesmo com aviso de possível duplicata (409 CONTA_DUPLICADA).</summary>
    bool CriarMesmoAssim = false);

public sealed record AtualizarContaReceberRequest(
    Guid Id,
    string? NumeroDocumento,
    DateOnly DataEmissao,
    Guid? RecebedorId,
    Guid PagadorId,
    DateOnly DataVencimento,
    Guid FormaPagamentoId,
    Guid? CartaoId,
    Guid? ContaBancariaId,
    DateOnly? DataLiquidacao,
    decimal ValorOriginal,
    decimal ValorDesconto,
    decimal ValorJuros,
    decimal ValorMulta,
    int QuantidadeParcelas,
    string Descricao,
    string? Observacao,
    IReadOnlyCollection<RateioRequest> Rateios,
    RecorrenciaConfigRequest? Recorrencia,
    bool AtualizarParcelasFuturas = false,
    /// <summary>Leva descrição, vencimento e valores para a conta vinculada, na mesma transação.</summary>
    bool PropagarParaVinculada = false,
    /// <summary>Cotas da conta única: null não altera, 2+ substitui (soma = valor líquido), vazia remove a divisão.</summary>
    IReadOnlyCollection<ParticipanteContaRequest>? Participantes = null);

public sealed record CancelarContaReceberRequest(
    bool? PausarRecorrenciaRelacionada = null,
    bool? CancelarParcelasFuturas = null,
    /// <summary>Cancela também a conta vinculada (a pagar ou a receber), na mesma transação.</summary>
    bool? CancelarContaVinculada = null);

public sealed record LiquidarContaReceberRequest(
    decimal ValorLiquidacao,
    DateOnly DataLiquidacao,
    Guid ContaBancariaId,
    Guid? FormaPagamentoId = null,
    bool AtualizarValorConta = false,
    bool AtualizarRecorrencia = false,
    bool CancelarValorRestante = false,
    IReadOnlyCollection<MeioPagamentoLiquidacaoRequest>? MeiosPagamento = null);

public sealed record ContaReceberResumoResponse(
    Guid Id,
    string? NumeroDocumento,
    string Descricao,
    Guid PagadorId,
    string PagadorNome,
    string? RecebedorNome,
    DateOnly DataEmissao,
    DateOnly DataVencimento,
    DateOnly? DataLiquidacao,
    Guid FormaPagamentoId,
    string FormaPagamentoNome,
    decimal ValorLiquido,
    decimal? ValorPago,
    string StatusCodigo,
    string StatusNome,
    int QuantidadeParcelas,
    int NumeroParcela,
    Guid? GrupoParcelamentoId,
    bool EhRecorrente,
    /// <summary>Cotas da conta única dividida (vazio quando a conta não é dividida).</summary>
    IReadOnlyCollection<ParticipanteContaResponse>? Participantes = null,
    /// <summary>Conta do outro lado do reembolso (link "Ver reembolso" da lista).</summary>
    Guid? ContaVinculadaId = null)
{
    public IReadOnlyCollection<ParticipanteContaResponse> Participantes { get; init; } = Participantes ?? [];
}

public sealed record ContaReceberListSummaryResponse(
    int TotalRegistros,
    decimal ValorTotal,
    decimal TotalPendente,
    decimal TotalVencido,
    decimal TotalVencendoHoje,
    decimal TotalLiquidado);

public sealed record ContaReceberListResponse(
    IReadOnlyCollection<ContaReceberResumoResponse> Items,
    int Page,
    int PageSize,
    int TotalItems,
    int TotalPages,
    ContaReceberListSummaryResponse Summary);

public sealed record ContaReceberDetalheResponse(
    Guid Id,
    string? NumeroDocumento,
    DateOnly DataEmissao,
    Guid? RecebedorId,
    string? RecebedorNome,
    Guid PagadorId,
    string PagadorNome,
    DateOnly DataVencimento,
    DateOnly? DataLiquidacao,
    Guid FormaPagamentoId,
    string FormaPagamentoNome,
    bool FormaPagamentoEhCartao,
    bool FormaPagamentoBaixarAutomaticamente,
    Guid? CartaoId,
    string? CartaoNome,
    Guid? ContaBancariaId,
    string? ContaBancariaNome,
    decimal ValorOriginal,
    decimal ValorDesconto,
    decimal ValorJuros,
    decimal ValorMulta,
    decimal ValorLiquido,
    decimal? ValorPago,
    int QuantidadeParcelas,
    int NumeroParcela,
    Guid? GrupoParcelamentoId,
    string Descricao,
    string? Observacao,
    string StatusCodigo,
    string StatusNome,
    bool EhRecorrente,
    LancamentoOrigem Origem,
    RecorrenciaResponse? Recorrencia,
    IReadOnlyCollection<RateioResponse> Rateios,
    DateTime CreatedAtUtc,
    DateTime UpdatedAtUtc,
    ContaVinculadaResumo? ContaVinculada = null,
    Guid? GrupoReembolsoId = null,
    Guid? GrupoRecebedoresId = null,
    GrupoReembolsoInfo? GrupoReembolso = null,
    GrupoPagadoresInfo? GrupoRecebedores = null,
    /// <summary>Cotas da conta única dividida (vazio quando a conta não é dividida).</summary>
    IReadOnlyCollection<ParticipanteContaResponse>? Participantes = null)
{
    public IReadOnlyCollection<ParticipanteContaResponse> Participantes { get; init; } = Participantes ?? [];
}
