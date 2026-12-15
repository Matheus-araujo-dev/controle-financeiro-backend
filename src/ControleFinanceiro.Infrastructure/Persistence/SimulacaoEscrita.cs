using ControleFinanceiro.Application.Common.Persistence;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Infrastructure.Persistence;

/// <summary>
/// Simulação de escrita para validação prévia: roda a operação numa transação e sempre
/// faz rollback. Operações atômicas aninhadas (<see cref="AtomicOperation"/>) enxergam a
/// transação corrente e não commitam por conta própria.
/// </summary>
public sealed class SimulacaoEscrita(AppDbContext db) : ISimulacaoEscrita
{
    public async Task<T> ExecutarSemGravarAsync<T>(Func<Task<T>> operation, CancellationToken cancellationToken)
    {
        if (db.Database.CurrentTransaction is not null)
            return await operation();

        // Com NpgsqlRetryingExecutionStrategy, transação manual só é aceita dentro da estratégia.
        return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            try
            {
                return await operation();
            }
            finally
            {
                await transaction.RollbackAsync(CancellationToken.None);
                db.ChangeTracker.Clear();
            }
        });
    }
}
