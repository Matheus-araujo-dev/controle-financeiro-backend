namespace ControleFinanceiro.Contracts.Dashboard;

// ── DRE doméstica ────────────────────────────────────────────────────────────

public sealed record RelatorioDreQueryRequest
{
    /// <summary>Mês (yyyy-MM). Padrão: mês atual.</summary>
    public string? MesReferencia { get; init; }

    /// <summary>Filtro Responsável da aba DRE.</summary>
    public Guid? ResponsavelId { get; init; }
}

/// <summary>
/// DRE doméstica: receitas e despesas por conta gerencial, totais e resultado. Mesma base de
/// /dashboard/contas-gerenciais/resumo (data de vencimento, mesma base do resultado do mês, soma dos rateios).
/// </summary>
public sealed record RelatorioDreResponse(
    string MesReferencia,
    string BaseData,
    IReadOnlyList<RelatorioDreLinhaResponse> Receitas,
    decimal TotalReceitas,
    IReadOnlyList<RelatorioDreLinhaResponse> Despesas,
    decimal TotalDespesas,
    decimal Resultado);

public sealed record RelatorioDreLinhaResponse(
    Guid ContaGerencialId,
    string? Codigo,
    string Descricao,
    decimal Valor,
    decimal? Percentual);

// ── Alertas inteligentes ─────────────────────────────────────────────────────

public sealed record RelatorioAlertasInteligentesQueryRequest
{
    /// <summary>Mês de referência (yyyy-MM). Padrão: mês atual.</summary>
    public string? MesReferencia { get; init; }
}

public sealed record RelatorioAlertasInteligentesResponse(
    string MesReferencia,
    IReadOnlyList<RelatorioAlertaInteligenteResponse> Itens);

/// <summary>Severidade: <c>danger</c>, <c>warning</c> ou <c>info</c>. Ordenados por severidade.</summary>
public sealed record RelatorioAlertaInteligenteResponse(
    string Id,
    string Severidade,
    string Titulo,
    string Descricao,
    string Icone,
    decimal? Valor,
    int? Quantidade);

// ── Inadimplência (aging) ────────────────────────────────────────────────────

public sealed record RelatorioInadimplenciaQueryRequest
{
    /// <summary>Mês de referência (yyyy-MM): vencidas até o fim do mês. Padrão: mês atual.</summary>
    public string? MesReferencia { get; init; }

    /// <summary>"pagar" e/ou "receber" (repita o parâmetro). Vazio = ambos.</summary>
    public IReadOnlyCollection<string>? Tipo { get; init; }

    public string? Search { get; init; }

    /// <summary>Pessoa da casa: pagador da conta a pagar, recebedor da conta a receber.</summary>
    public Guid? ResponsavelId { get; init; }
}

public sealed record RelatorioInadimplenciaResponse(
    string MesReferencia,
    DateOnly DataReferencia,
    int Quantidade,
    decimal ValorTotal,
    int MaiorAtrasoDias,
    IReadOnlyList<RelatorioInadimplenciaFaixaResponse> Faixas,
    IReadOnlyList<RelatorioInadimplenciaItemResponse> Itens);

public sealed record RelatorioInadimplenciaFaixaResponse(string Faixa, int Quantidade, decimal Valor);

public sealed record RelatorioInadimplenciaItemResponse(
    Guid Id,
    string Tipo,
    string Descricao,
    string? Pessoa,
    DateOnly DataVencimento,
    decimal Valor,
    string StatusNome,
    int DiasAtraso,
    string Faixa);
