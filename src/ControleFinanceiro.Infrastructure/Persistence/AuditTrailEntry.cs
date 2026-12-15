using ControleFinanceiro.SharedKernel.Common;

namespace ControleFinanceiro.Infrastructure.Persistence;

public sealed class AuditTrailEntry : Entity
{
    public string EntityName { get; private set; } = string.Empty;
    public Guid EntityId { get; private set; }
    public string Action { get; private set; } = string.Empty;
    public string ExecutedBy { get; private set; } = "system";
    public DateTime OccurredAtUtc { get; private set; }
    public string? BeforeJson { get; private set; }
    public string? AfterJson { get; private set; }

    /// <summary>
    /// Família dona do registro auditado, quando há. Permite anonimizar a trilha de uma família
    /// expurgada (LGPD) sem procurar o id dentro do JSON.
    /// </summary>
    public Guid? FamiliaId { get; private set; }

    /// <summary>
    /// Canal da alteração (ver <see cref="OrigemAuditoria"/>): tela, MCP, importação, recorrência
    /// automática, sistema… Nulo nas linhas gravadas antes da coluna existir.
    /// </summary>
    public string? Origem { get; private set; }

    public static AuditTrailEntry Create(
        string entityName,
        Guid entityId,
        string action,
        DateTime occurredAtUtc,
        string? executedBy = null,
        string? beforeJson = null,
        string? afterJson = null,
        Guid? familiaId = null,
        string? origem = null)
    {
        return new AuditTrailEntry
        {
            EntityName = entityName,
            EntityId = entityId,
            Action = action,
            OccurredAtUtc = occurredAtUtc,
            ExecutedBy = string.IsNullOrWhiteSpace(executedBy) ? "system" : executedBy.Trim(),
            BeforeJson = beforeJson,
            AfterJson = afterJson,
            FamiliaId = familiaId is { } id && id != Guid.Empty ? id : null,
            Origem = string.IsNullOrWhiteSpace(origem) ? null : origem.Trim()
        };
    }
}
