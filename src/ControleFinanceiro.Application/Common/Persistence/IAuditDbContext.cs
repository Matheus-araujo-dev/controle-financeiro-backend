namespace ControleFinanceiro.Application.Common.Persistence;

public sealed record AuditEntryDto(
    Guid Id,
    string EntityName,
    Guid EntityId,
    string Action,
    string ExecutedBy,
    DateTime OccurredAtUtc,
    string? BeforeJson,
    string? AfterJson,
    string? Origem = null);

/// <summary>Consulta à trilha de auditoria, sempre restrita a uma família.</summary>
public sealed record FiltroAuditoria(
    Guid FamiliaId,
    IReadOnlyCollection<string> EntityNames,
    Guid? EntityId = null,
    DateTime? DeUtc = null,
    DateTime? AteUtc = null,
    IReadOnlyCollection<string>? Autores = null,
    string? Origem = null,
    string? Action = null,
    int Skip = 0,
    int Take = 50);

public interface IAuditDbContext
{
    Task<IReadOnlyList<AuditEntryDto>> GetAuditEntriesAsync(
        string entityName,
        Guid entityId,
        CancellationToken cancellationToken);

    /// <summary>Entradas da família que passam no filtro, mais recentes primeiro, e o total.</summary>
    Task<(IReadOnlyList<AuditEntryDto> Itens, int Total)> ConsultarAuditoriaAsync(
        FiltroAuditoria filtro,
        CancellationToken cancellationToken);

    /// <summary>
    /// Fixa a origem das próximas gravações deste contexto (job, importação, recorrência automática).
    /// Sem chamada, vale o canal da requisição HTTP; fora de requisição, "Sistema".
    /// </summary>
    void DefinirOrigemAuditoria(string origem);
}
