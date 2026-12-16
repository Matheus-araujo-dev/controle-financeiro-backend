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
    Guid? RecebedorId = null,
    /// <summary>
    /// Origem que é ocorrência de despesa recorrente: true (ou null, o padrão) torna o reembolso recorrente —
    /// todas as ocorrências da despesa, as já geradas e as futuras, ganham o seu reembolso; false reembolsa só
    /// esta ocorrência. Ignorado quando a origem não é recorrente ou o reembolso é parcelado.
    /// </summary>
    bool? AplicarNaRecorrencia = null);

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
    IReadOnlyList<ReembolsoContaResumo> ContasReceber,
    /// <summary>Reembolso recorrente: ligado à recorrência da despesa (cada ocorrência ganha o seu).</summary>
    bool Recorrente = false,
    Guid? RegraRecorrenciaId = null);

/// <summary>Modelo do reembolso recorrente (o que cada ocorrência nova da despesa recebe).</summary>
public sealed record ReembolsoRecorrenteInfo(
    Guid GrupoReembolsoId,
    Guid RegraRecorrenciaId,
    decimal ValorTotal,
    int DiaVencimento,
    int DeslocamentoMeses,
    string CompetenciaInicial,
    IReadOnlyList<Guid> PagadoresIds,
    IReadOnlyList<string> PagadoresNomes,
    Guid? RecebedorId,
    string? RecebedorNome,
    Guid FormaPagamentoId,
    IReadOnlyList<Guid> ContasGerenciaisIds,
    string Descricao);

/// <summary>
/// Edição de um reembolso recorrente a partir de uma das contas dele. Escopo "SoEsta" muda só a conta
/// informada; "EstaEFuturas" muda ela e as seguintes em aberto (liquidadas nunca mudam) e o modelo da
/// recorrência, para as ocorrências geradas depois. Campos nulos ficam como estão.
/// </summary>
public sealed record PropagarReembolsoRecorrenteRequest(
    Guid ContaReceberId,
    string Escopo,
    /// <summary>Valor de cada conta do reembolso (com um pagador, o valor do reembolso da ocorrência).</summary>
    decimal? Valor = null,
    Guid? PagadorId = null,
    Guid? RecebedorId = null,
    Guid? FormaPagamentoId = null,
    /// <summary>Conta gerencial (categoria de receita) que passa a receber todo o rateio.</summary>
    Guid? ContaGerencialId = null,
    /// <summary>Dia do vencimento (1–31); nos meses curtos vale o último dia.</summary>
    int? DiaVencimento = null);

public sealed record ItemPropagacaoReembolso(
    Guid ContaReceberId,
    string Competencia,
    DateOnly VencimentoAtual,
    DateOnly VencimentoNovo,
    decimal ValorAtual,
    decimal ValorNovo,
    string StatusCodigo,
    /// <summary>A conta já tinha sido editada individualmente (difere do modelo) e será sobrescrita.</summary>
    bool EditadaIndividualmente);

/// <summary>Prévia (ou resultado) da edição de reembolso recorrente: o mesmo resumo na tela e no MCP.</summary>
public sealed record PropagacaoReembolsoResponse(
    Guid GrupoReembolsoId,
    string Escopo,
    bool Aplicada,
    int TotalAlteradas,
    int LiquidadasIgnoradas,
    IReadOnlyList<ItemPropagacaoReembolso> Itens,
    string Resumo);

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
    int ContasReceberLiberadas = 0,
    /// <summary>Reembolso recorrente: contas já liquidadas que ficaram (só as em aberto são canceladas).</summary>
    int ContasReceberMantidas = 0,
    bool Recorrente = false);

/// <summary>Resumo de grupo de reembolso retornado no detalhe de ContaPagar/ContaReceber.</summary>
public sealed record GrupoReembolsoInfo(
    Guid GrupoReembolsoId,
    IReadOnlyList<ContaVinculadaResumo> Contas,
    /// <summary>Preenchido quando o reembolso é recorrente (ligado à recorrência da despesa).</summary>
    ReembolsoRecorrenteInfo? Recorrente = null,
    /// <summary>
    /// Recorrência da despesa de origem, quando há: com reembolso não recorrente, a tela oferece
    /// "Aplicar a toda a recorrência".
    /// </summary>
    Guid? RegraRecorrenciaOrigemId = null);

/// <summary>Resumo do grupo de pagadores de um mesmo lançamento.</summary>
public sealed record GrupoPagadoresInfo(
    Guid GrupoPagadoresId,
    IReadOnlyList<ContaVinculadaResumo> Contas);

/// <summary>
/// Reembolso recorrente visto pela tela de recorrências: modelo, despesa de origem, período e as
/// contas a receber geradas (uma por ocorrência da despesa).
/// </summary>
public sealed record ReembolsoRecorrenteDetalheResponse(
    ReembolsoRecorrenteInfo Modelo,
    Guid RecorrenciaDespesaId,
    string RecorrenciaDespesaDescricao,
    decimal RecorrenciaDespesaValor,
    bool Ativa,
    bool Encerrada,
    DateOnly? DataInicio,
    DateOnly? DataFim,
    /// <summary>Primeira conta em aberto (ponto de partida da edição "esta e as futuras").</summary>
    Guid? ProximaContaEmAbertoId,
    IReadOnlyList<OcorrenciaReembolsoRecorrenteResponse> Ocorrencias);

public sealed record OcorrenciaReembolsoRecorrenteResponse(
    Guid ContaReceberId,
    DateOnly DataVencimento,
    decimal Valor,
    string StatusCodigo,
    string StatusNome,
    string PagadorNome,
    string? RecebedorNome,
    bool EmAberto);
