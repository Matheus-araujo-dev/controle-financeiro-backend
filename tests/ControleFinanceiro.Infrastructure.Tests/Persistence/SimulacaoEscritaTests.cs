using ControleFinanceiro.Domain.Identidade;
using ControleFinanceiro.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace ControleFinanceiro.Infrastructure.Tests.Persistence;

public sealed class SimulacaoEscritaTests
{
    [Fact]
    public async Task ExecutarSemGravar_ComEstrategiaDeRetry_RodaEDesfazAEscrita()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(connection, o => o.ExecutionStrategy(d => new EstrategiaComRetry(d)))
            .Options;
        await using var db = new AppDbContext(options);
        await db.Database.EnsureCreatedAsync();
        var simulacao = new SimulacaoEscrita(db);

        var resultado = await simulacao.ExecutarSemGravarAsync(async () =>
        {
            db.Familias.Add(Familia.Criar("Simulada"));
            await db.SaveChangesAsync();
            return await db.Familias.CountAsync();
        }, CancellationToken.None);

        resultado.Should().Be(1);
        (await db.Familias.CountAsync()).Should().Be(0);
    }

    private sealed class EstrategiaComRetry(ExecutionStrategyDependencies dependencies)
        : ExecutionStrategy(dependencies, 3, TimeSpan.FromMilliseconds(10))
    {
        protected override bool ShouldRetryOn(Exception exception) => false;
    }
}
