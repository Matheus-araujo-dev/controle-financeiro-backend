using ControleFinanceiro.Application.Privacidade;
using ControleFinanceiro.Infrastructure.Persistence;
using ControleFinanceiro.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Infrastructure.Privacidade;

public sealed class AuditoriaPrivacidade(AppDbContext db, IClock clock) : IAuditoriaPrivacidade
{
    public async Task RegistrarEventoAsync(
        string evento, Guid entidadeId, string executadoPor, Guid? familiaId, CancellationToken cancellationToken)
    {
        db.AuditTrailEntries.Add(AuditTrailEntry.Create(
            evento, entidadeId, "Executed", clock.UtcNow, executadoPor, familiaId: familiaId));
        await db.SaveChangesAsync(cancellationToken);
    }

    public Task<int> AnonimizarAutorAsync(
        IReadOnlyCollection<string> autores, string substituto, CancellationToken cancellationToken)
    {
        var valores = autores.Where(a => !string.IsNullOrWhiteSpace(a)).Select(a => a.Trim()).Distinct().ToArray();
        if (valores.Length == 0)
        {
            return Task.FromResult(0);
        }

        return db.AuditTrailEntries
            .Where(a => valores.Contains(a.ExecutedBy))
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.ExecutedBy, substituto), cancellationToken);
    }

    public Task<int> RemoverConteudoAsync(IReadOnlyCollection<Guid> entidadeIds, CancellationToken cancellationToken)
    {
        if (entidadeIds.Count == 0)
        {
            return Task.FromResult(0);
        }

        var ids = entidadeIds.Distinct().ToArray();
        return db.AuditTrailEntries
            .Where(a => ids.Contains(a.EntityId))
            .ExecuteUpdateAsync(s => s
                .SetProperty(a => a.BeforeJson, (string?)null)
                .SetProperty(a => a.AfterJson, (string?)null), cancellationToken);
    }
}
