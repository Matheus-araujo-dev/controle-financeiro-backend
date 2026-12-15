using ControleFinanceiro.Contracts.Financeiro.Common;

namespace ControleFinanceiro.Contracts.Auditoria;

/// <summary>
/// Uma alteração registrada na trilha de auditoria, já legível: entidade pelo nome, autor pelo nome,
/// origem (tela, MCP, importação, recorrência automática, sistema) e campos como "antes → depois".
/// </summary>
public sealed record AuditoriaEntradaResponse(
    Guid Id,
    string TipoEntidade,
    string TipoEntidadeRotulo,
    Guid EntidadeId,
    string EntidadeDescricao,
    bool EntidadeExcluida,
    string Acao,
    string RealizadoPor,
    string? Origem,
    string OrigemRotulo,
    DateTime OcorreuEmUtc,
    IReadOnlyList<AlteracaoCampoResponse> Alteracoes,
    Guid? RegraRecorrenciaId = null);

public sealed record AuditoriaListResponse(
    IReadOnlyList<AuditoriaEntradaResponse> Items,
    int Page,
    int PageSize,
    int TotalItems,
    int TotalPages);

/// <summary>Opção de filtro: membro da família ou API key que já pode ter gravado algo.</summary>
public sealed record AuditoriaAutorResponse(Guid Id, string Nome, string Tipo);

/// <summary>Opção de filtro com código e rótulo (tipo de entidade, origem, ação).</summary>
public sealed record AuditoriaOpcaoResponse(string Codigo, string Rotulo);

public sealed record AuditoriaOpcoesResponse(
    IReadOnlyList<AuditoriaOpcaoResponse> TiposEntidade,
    IReadOnlyList<AuditoriaOpcaoResponse> Origens,
    IReadOnlyList<AuditoriaOpcaoResponse> Acoes,
    IReadOnlyList<AuditoriaAutorResponse> Autores);
