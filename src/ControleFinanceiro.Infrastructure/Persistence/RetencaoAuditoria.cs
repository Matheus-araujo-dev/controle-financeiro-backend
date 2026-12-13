using ControleFinanceiro.Application.Common.Persistence;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Infrastructure.Persistence;

public sealed class RetencaoAuditoria(AppDbContext db) : IRetencaoAuditoria
{
    public Task<int> RemoverAnterioresAsync(DateTime limiteUtc, CancellationToken cancellationToken) =>
        db.AuditTrailEntries
            .Where(a => a.OccurredAtUtc < limiteUtc)
            .ExecuteDeleteAsync(cancellationToken);
}
