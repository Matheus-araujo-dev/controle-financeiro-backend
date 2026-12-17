using ControleFinanceiro.Contracts.Filters;

namespace ControleFinanceiro.Contracts.Financeiro.Common;

public enum TipoPeriodicidadeRecorrencia
{
    Mensal = 1
}

public enum TipoDiaRecorrencia
{
    DiaFixo = 1,
    DiaUtil = 2
}

public sealed record RecorrenciaConfigRequest(
    TipoPeriodicidadeRecorrencia TipoPeriodicidade,
    TipoDiaRecorrencia TipoDia,
    int DiaOrdemMensal,
    DateOnly? DataInicio,
    DateOnly? DataFim,
    bool PermiteEdicaoOcorrenciaIndividual,
    string? Observacao);

public sealed record RecorrenciaResponse(
    Guid Id,
    TipoPeriodicidadeRecorrencia TipoPeriodicidade,
    TipoDiaRecorrencia TipoDia,
    int DiaOrdemMensal,
    DateOnly DataInicio,
    DateOnly? DataFim,
    bool Ativa,
    bool PermiteEdicaoOcorrenciaIndividual,
    string? Observacao,
    bool Encerrada = false);

public sealed record RecorrenciaListQueryRequest : ListQueryRequest
{
    public bool? Ativa { get; init; }

    public string? Tipo { get; init; }

    public DateOnly? DataReferenciaInicial { get; init; }

    public DateOnly? DataReferenciaFinal { get; init; }
}

public sealed record RecorrenciaListItemResponse(
    Guid Id,
    TipoPeriodicidadeRecorrencia TipoPeriodicidade,
    TipoDiaRecorrencia TipoDia,
    int DiaOrdemMensal,
    DateOnly DataInicio,
    DateOnly? DataFim,
    bool Ativa,
    bool PermiteEdicaoOcorrenciaIndividual,
    string? Observacao,
    string ContaOrigemTipo,
    Guid ContaOrigemId,
    string Descricao,
    decimal ValorLiquido,
    string PessoaNome,
    string? PessoaSecundariaNome,
    bool Encerrada = false,
    /// <summary>Recebedor (conta a pagar) ou pagador (conta a receber) — a pessoa de <c>PessoaNome</c>.</summary>
    Guid? PessoaId = null,
    /// <summary>
    /// Responsável: pagador da conta a pagar ou recebedor da conta a receber — a pessoa de
    /// <c>PessoaSecundariaNome</c>. Nulo quando a conta não tem responsável.
    /// </summary>
    Guid? PessoaSecundariaId = null,
    /// <summary>Reembolso recorrente ligado a esta recorrência de despesa (null se não houver).</summary>
    ControleFinanceiro.Contracts.Financeiro.Reembolsos.ReembolsoRecorrenteInfo? ReembolsoRecorrente = null,
    /// <summary>
    /// Item de reembolso recorrente (<c>ContaOrigemTipo = "ReembolsoRecorrente"</c>): grupo do reembolso, que
    /// também é o <c>Id</c> do item. Nulo nas recorrências comuns.
    /// </summary>
    Guid? GrupoReembolsoId = null,
    /// <summary>Reembolso recorrente: recorrência da despesa de origem (nasce e morre com ela).</summary>
    Guid? RecorrenciaDespesaId = null,
    /// <summary>Reembolso recorrente: descrição da despesa de origem.</summary>
    string? RecorrenciaDespesaDescricao = null,
    /// <summary>
    /// O modelo da recorrência não tem membro responsável (pagador da conta a pagar / recebedor da conta a
    /// receber): as próximas ocorrências nascem sem responsável. A tela e o MCP acusam para corrigir.
    /// </summary>
    bool SemResponsavel = false);

public sealed record RecorrenciaListSummaryResponse(
    int TotalRegistros,
    decimal ValorTotal);

public sealed record RecorrenciaListResponse(
    IReadOnlyCollection<RecorrenciaListItemResponse> Items,
    int Page,
    int PageSize,
    int TotalItems,
    int TotalPages,
    RecorrenciaListSummaryResponse Summary);

public sealed record GerarOcorrenciasRecorrenciaRequest(DateOnly AteData);

public sealed record EncerrarRecorrenciaRequest(DateOnly DataFim);

public sealed record GerarOcorrenciasResultResponse(
    int RegrasEncontradas,
    int RegrasProcessadas,
    int OcorrenciasGeradas,
    int Erros);

/// <summary>
/// Horizonte de geração das recorrências da família. Com <c>GerarTodas</c>, as ocorrências vão até a
/// data fim de cada regra, limitadas a <c>MesesTetoGerarTodas</c> meses a partir de hoje (regra sem
/// data fim fica nesse teto e continua avançando mês a mês); <c>MesesAFrente</c> fica guardado, mas
/// não é usado enquanto o modo estiver ligado.
/// </summary>
public sealed record AtualizarConfiguracaoRecorrenciaRequest(int MesesAFrente, bool GerarTodas);

public sealed record ConfiguracaoRecorrenciaResponse(
    int MesesAFrente,
    bool GerarTodas,
    int MesesPadrao,
    int MesesMinimo,
    int MesesMaximo,
    int MesesTetoGerarTodas,
    DateOnly HorizonteAte,
    DateOnly LimiteGeracaoManualAte,
    int? OcorrenciasGeradas = null);

/// <summary>Uma ocorrência que a edição de uma conta recorrente vai alterar.</summary>
public sealed record ItemPreviaAlteracaoRecorrencia(
    Guid ContaId,
    /// <summary>Competência "aaaa-mm" do vencimento da ocorrência.</summary>
    string Competencia,
    DateOnly Vencimento,
    decimal ValorAtual,
    string StatusCodigo,
    /// <summary>A ocorrência futura já tinha sido editada à mão (difere do modelo) e será sobrescrita.</summary>
    bool EditadaIndividualmente);

/// <summary>
/// Prévia do alcance da edição de uma ocorrência de recorrência (conta a pagar ou a receber), calculada no
/// backend: a mesma na tela ("só esta" ou "esta e as futuras") e no MCP (alterar_lancamento com escopoRecorrencia).
/// "EstaEFuturas" muda esta e as futuras em aberto (liquidadas/parciais/canceladas nunca mudam) e o modelo da
/// recorrência, de onde nascem as próximas ocorrências do horizonte.
/// </summary>
public sealed record PreviaAlteracaoRecorrenciaResponse(
    Guid ContaId,
    Guid RegraRecorrenciaId,
    string Escopo,
    int TotalAlteradas,
    int LiquidadasIgnoradas,
    int EditadasSobrescritas,
    bool AtualizaModelo,
    IReadOnlyList<ItemPreviaAlteracaoRecorrencia> Itens,
    string Resumo);
