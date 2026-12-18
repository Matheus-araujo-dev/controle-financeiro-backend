using ControleFinanceiro.Contracts.Common;
using ControleFinanceiro.Contracts.Filters;
using ControleFinanceiro.Contracts.Financeiro.Common;
using ControleFinanceiro.Contracts.Financeiro.Reembolsos;

namespace ControleFinanceiro.Contracts.Financeiro.ContasPagar;

/// <summary>
/// Request para cursor pagination — use AfterCursor retornado pela resposta anterior.
/// </summary>
public sealed class ContaPagarCursorQueryRequest : CursorPageRequest
{
    public string? Search { get; init; }
    public Guid? RecebedorId { get; init; }
    public DateOnly? DataVencimentoInicial { get; init; }
    public DateOnly? DataVencimentoFinal { get; init; }
    public string[]? StatusCodigos { get; init; }
}

public enum LancamentoOrigem
{
    Manual = 1,
    Recorrencia = 2,
    Importacao = 3,
    AgenteIA = 4,
    Plano = 5
}

public sealed record ContaPagarListQueryRequest : ListQueryRequest
{
    public string? NumeroDocumento { get; init; }

    public string? Descricao { get; init; }

    public Guid? RecebedorId { get; init; }

    public IReadOnlyCollection<Guid>? RecebedorIds { get; init; }

    public Guid? FormaPagamentoId { get; init; }

    public IReadOnlyCollection<Guid>? FormaPagamentoIds { get; init; }

    public IReadOnlyCollection<Guid>? PagadorIds { get; init; }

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

    /// <summary>Filtro parcial (sem diferenciar maiúsculas) pelo nome do recebedor.</summary>
    public string? RecebedorNome { get; init; }

    /// <summary>Filtro parcial pelo nome do pagador (membro responsável).</summary>
    public string? PagadorNome { get; init; }

    /// <summary>Filtro parcial pelo nome da forma de pagamento.</summary>
    public string? FormaPagamentoNome { get; init; }

    public IReadOnlyCollection<Guid>? CartaoIds { get; init; }

    /// <summary>Filtro parcial pelo nome do cartão (compras de cartão só aparecem com o status EM_FATURA).</summary>
    public string? CartaoNome { get; init; }

    public IReadOnlyCollection<Guid>? ContaGerencialIds { get; init; }

    /// <summary>Filtro parcial pela categoria (conta gerencial de algum rateio).</summary>
    public string? ContaGerencialNome { get; init; }
}

public sealed record CriarContaPagarRequest(
    Guid? OrigemCompraPlanejadaId,
    string? NumeroDocumento,
    DateOnly DataEmissao,
    Guid? PagadorId,
    Guid RecebedorId,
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
    DateOnly? DataCompra = null,
    bool ForcarProximaFatura = false,
    Guid? ContaVinculadaOrigemId = null,
    /// <summary>Quando informado com 2+ ids, cria uma conta por pagador. Se ValoresPorPagador tiver o mesmo comprimento, usa valores customizados; caso contrário divide igualmente.</summary>
    IReadOnlyList<Guid>? PagadoresAdicionaisIds = null,
    IReadOnlyList<decimal>? ValoresPorPagador = null,
    /// <summary>Com 2+ pessoas: uma conta por pessoa (padrão) ou uma conta única com cotas.</summary>
    ModoDivisaoConta? ModoDivisao = null,
    /// <summary>Pix copia-e-cola, chave Pix ou linha digitável/código de barras do boleto (tipo detectado e normalizado).</summary>
    string? CodigoPagamento = null,
    /// <summary>Confirma a criação mesmo com aviso de possível duplicata (409 CONTA_DUPLICADA).</summary>
    bool CriarMesmoAssim = false);

public sealed record AtualizarContaPagarRequest(
    Guid Id,
    string? NumeroDocumento,
    DateOnly DataEmissao,
    Guid? PagadorId,
    Guid RecebedorId,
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
    DateOnly? DataCompra = null,
    bool ForcarProximaFatura = false,
    /// <summary>Leva descrição, vencimento e valores para a conta vinculada, na mesma transação.</summary>
    bool PropagarParaVinculada = false,
    /// <summary>Cotas da conta única: null não altera, 2+ substitui (soma = valor líquido), vazia remove a divisão.</summary>
    IReadOnlyCollection<ParticipanteContaRequest>? Participantes = null,
    /// <summary>Código de pagamento: null mantém o atual, vazio remove, preenchido substitui.</summary>
    string? CodigoPagamento = null);

public sealed record LiquidarContaPagarRequest(
    decimal ValorLiquidacao,
    DateOnly DataLiquidacao,
    Guid ContaBancariaId,
    Guid? FormaPagamentoId = null,
    bool AtualizarValorConta = false,
    bool AtualizarRecorrencia = false,
    bool CancelarValorRestante = false,
    IReadOnlyCollection<MeioPagamentoLiquidacaoRequest>? MeiosPagamento = null);

public sealed record CancelarContaPagarRequest(
    bool? CancelarPlanejamentoRelacionado = null,
    bool? PausarRecorrenciaRelacionada = null,
    bool? CancelarParcelasFuturas = null,
    /// <summary>Cancela também a conta vinculada (a receber ou a pagar), na mesma transação.</summary>
    bool? CancelarContaVinculada = null);

public sealed record ContaPagarResumoResponse(
    Guid Id,
    string? NumeroDocumento,
    string Descricao,
    Guid RecebedorId,
    string RecebedorNome,
    string? PagadorNome,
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
    /// <summary>Cartão da compra (só nas compras de cartão, que aparecem com o filtro EM_FATURA).</summary>
    Guid? CartaoId = null,
    /// <summary>Conta consolidada que paga uma fatura de cartão (não é uma compra).</summary>
    bool EhContaDaFatura = false,
    /// <summary>Fatura que a conta paga (conta da fatura) ou em que a compra entrou.</summary>
    Guid? FaturaCartaoId = null,
    /// <summary>Plano que gerou a conta ao adiantar uma parcela.</summary>
    Guid? PlanoId = null,
    /// <summary>Cotas da conta única dividida (vazio quando a conta não é dividida).</summary>
    IReadOnlyCollection<ParticipanteContaResponse>? Participantes = null,
    /// <summary>Código de pagamento da conta e o código efetivo (da conta ou a chave Pix padrão do recebedor).</summary>
    CodigoPagamentoResponse? Pagamento = null,
    /// <summary>Conta do outro lado do reembolso (link "Ver reembolso" da lista).</summary>
    Guid? ContaVinculadaId = null)
{
    public IReadOnlyCollection<ParticipanteContaResponse> Participantes { get; init; } = Participantes ?? [];
}

public sealed record ContaPagarListSummaryResponse(
    int TotalRegistros,
    decimal ValorTotal,
    decimal TotalPendente,
    decimal TotalVencido,
    decimal TotalVencendoHoje,
    decimal TotalLiquidado);

public sealed record ContaPagarListResponse(
    IReadOnlyCollection<ContaPagarResumoResponse> Items,
    int Page,
    int PageSize,
    int TotalItems,
    int TotalPages,
    ContaPagarListSummaryResponse Summary);

public sealed record ContaPagarDetalheResponse(
    Guid Id,
    string? NumeroDocumento,
    DateOnly DataEmissao,
    Guid? PagadorId,
    string? PagadorNome,
    Guid RecebedorId,
    string RecebedorNome,
    DateOnly DataVencimento,
    DateOnly? DataLiquidacao,
    DateOnly? DataCompra,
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
    Guid? OrigemCompraPlanejadaId,
    string Descricao,
    string? Observacao,
    string StatusCodigo,
    string StatusNome,
    bool EhRecorrente,
    LancamentoOrigem Origem,
    RecorrenciaResponse? Recorrencia,
    string? CompetenciaFaturaCartao,
    DateOnly? DataFechamentoFaturaCartao,
    DateOnly? DataVencimentoFaturaCartao,
    string? StatusFaturaCartao,
    IReadOnlyCollection<RateioResponse> Rateios,
    DateTime CreatedAtUtc,
    DateTime UpdatedAtUtc,
    ContaVinculadaResumo? ContaVinculada = null,
    Guid? GrupoReembolsoId = null,
    Guid? GrupoPagadoresId = null,
    GrupoReembolsoInfo? GrupoReembolso = null,
    GrupoPagadoresInfo? GrupoPagadores = null,
    /// <summary>Cotas da conta única dividida (vazio quando a conta não é dividida).</summary>
    IReadOnlyCollection<ParticipanteContaResponse>? Participantes = null,
    /// <summary>Código de pagamento da conta e o código efetivo (da conta ou a chave Pix padrão do recebedor).</summary>
    CodigoPagamentoResponse? Pagamento = null)
{
    public IReadOnlyCollection<ParticipanteContaResponse> Participantes { get; init; } = Participantes ?? [];
}
