using ControleFinanceiro.Contracts.Financeiro.Common;

namespace ControleFinanceiro.Contracts.Financeiro.Reembolsos;

/// <summary>
/// Cria contas a receber (reembolso) a partir de uma conta a pagar existente.
/// Quando ParcelarIgual = true, gera uma conta por parcela original × pagador.
/// Quando ParcelarIgual = false, gera uma conta por pagador com DataVencimento informado.
/// </summary>
public sealed record CriarReembolsoContaPagarRequest(
    /// <summary>Id de qualquer parcela do grupo de contas a pagar de origem.</summary>
    Guid ContaOrigemId,
    /// <summary>Se verdadeiro, distribui o reembolso nas mesmas datas das parcelas originais.</summary>
    bool ParcelarIgual,
    /// <summary>Valor total do reembolso (pode diferir do valor original).</summary>
    decimal ValorTotal,
    /// <summary>Um ou mais responsáveis que pagarão o reembolso. Cada um gera contas independentes.</summary>
    IReadOnlyList<Guid> PagadoresIds,
    Guid FormaPagamentoId,
    /// <summary>Usado apenas quando ParcelarIgual = false.</summary>
    DateOnly DataVencimento,
    string Descricao,
    string? Observacao,
    IReadOnlyList<RateioRequest> Rateios,
    /// <summary>Membro que recebe o reembolso. Null herda o pagador (responsável) da conta de origem.</summary>
    Guid? RecebedorId = null);

/// <summary>Resumo de uma conta gerada no reembolso (para exibição em lote).</summary>
public sealed record ReembolsoContaResumo(
    Guid Id,
    Guid PagadorId,
    string PagadorNome,
    int NumeroParcela,
    int QuantidadeParcelas,
    decimal ValorLiquido,
    DateOnly DataVencimento,
    string Descricao,
    Guid? RecebedorId = null,
    string? RecebedorNome = null,
    Guid? StatusContaId = null);

public sealed record CriarReembolsoContaPagarResponse(
    Guid GrupoReembolsoId,
    IReadOnlyList<ReembolsoContaResumo> ContasReceber);

/// <summary>
/// Cria contas a pagar (reembolso/repasse) a partir de uma conta a receber existente — o sentido
/// inverso de <see cref="CriarReembolsoContaPagarRequest"/>, igual ao "Gerar Reembolso" da tela
/// nos dois formulários. Quando ParcelarIgual = true, gera uma conta por parcela original ×
/// recebedor; quando false, uma conta por recebedor com DataVencimento informado.
/// </summary>
public sealed record CriarReembolsoContaReceberRequest(
    /// <summary>Id de qualquer parcela do grupo de contas a receber de origem.</summary>
    Guid ContaOrigemId,
    /// <summary>Se verdadeiro, distribui o reembolso nas mesmas datas das parcelas originais.</summary>
    bool ParcelarIgual,
    /// <summary>Valor total do reembolso (pode diferir do valor original).</summary>
    decimal ValorTotal,
    /// <summary>Um ou mais responsáveis que receberão o reembolso. Cada um gera contas independentes.</summary>
    IReadOnlyList<Guid> RecebedoresIds,
    Guid FormaPagamentoId,
    /// <summary>Usado apenas quando ParcelarIgual = false.</summary>
    DateOnly DataVencimento,
    string Descricao,
    string? Observacao,
    IReadOnlyList<RateioRequest> Rateios,
    /// <summary>Membro que paga o repasse. Null herda o recebedor (responsável) da conta de origem.</summary>
    Guid? PagadorId = null);

/// <summary>Resumo de uma conta a pagar gerada no reembolso de uma conta a receber.</summary>
public sealed record ReembolsoContaPagarResumo(
    Guid Id,
    Guid RecebedorId,
    string RecebedorNome,
    int NumeroParcela,
    int QuantidadeParcelas,
    decimal ValorLiquido,
    DateOnly DataVencimento,
    string Descricao,
    Guid? PagadorId = null,
    string? PagadorNome = null,
    Guid? StatusContaId = null);

public sealed record CriarReembolsoContaReceberResponse(
    Guid GrupoReembolsoId,
    IReadOnlyList<ReembolsoContaPagarResumo> ContasPagar);

/// <summary>
/// Resultado de cancelar um reembolso: as contas geradas abertas são canceladas e a origem é
/// liberada. Reembolso de conta a pagar preenche ContasReceberCanceladas/ContasPagarLiberadas; o de
/// conta a receber, ContasPagarCanceladas/ContasReceberLiberadas.
/// </summary>
public sealed record CancelarReembolsoResponse(
    Guid GrupoReembolsoId,
    int ContasReceberCanceladas,
    int ContasPagarLiberadas,
    int ContasPagarCanceladas = 0,
    int ContasReceberLiberadas = 0);

/// <summary>Resumo de grupo de reembolso retornado no detalhe de ContaPagar/ContaReceber.</summary>
public sealed record GrupoReembolsoInfo(
    Guid GrupoReembolsoId,
    IReadOnlyList<ContaVinculadaResumo> Contas);

/// <summary>Resumo do grupo de pagadores de um mesmo lançamento.</summary>
public sealed record GrupoPagadoresInfo(
    Guid GrupoPagadoresId,
    IReadOnlyList<ContaVinculadaResumo> Contas);
