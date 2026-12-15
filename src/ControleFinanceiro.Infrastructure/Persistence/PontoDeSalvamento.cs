using ControleFinanceiro.Application.Common.Persistence;

namespace ControleFinanceiro.Infrastructure.Persistence;

/// <summary>Savepoint na transação corrente (sem transação, apenas executa).</summary>
public sealed class PontoDeSalvamento(AppDbContext db) : IPontoDeSalvamento
{
    public async Task<T> ExecutarAsync<T>(Func<Task<T>> operacao, Func<T, bool> manter, CancellationToken cancellationToken)
    {
        var transacao = db.Database.CurrentTransaction;
        if (transacao is null)
            return await operacao();

        var nome = "item_" + Guid.NewGuid().ToString("N");
        await transacao.CreateSavepointAsync(nome, cancellationToken);
        T resultado;
        try
        {
            resultado = await operacao();
        }
        catch
        {
            await transacao.RollbackToSavepointAsync(nome, CancellationToken.None);
            db.ChangeTracker.Clear();
            throw;
        }

        if (manter(resultado))
            await transacao.ReleaseSavepointAsync(nome, cancellationToken);
        else
            await transacao.RollbackToSavepointAsync(nome, cancellationToken);

        db.ChangeTracker.Clear();
        return resultado;
    }
}
