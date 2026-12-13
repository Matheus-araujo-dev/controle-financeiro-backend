using ControleFinanceiro.Api.BackgroundServices;
using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Xunit;

namespace ControleFinanceiro.Api.Tests.Persistence;

/// <summary>
/// TST-03: as migrations são aplicadas de verdade, num PostgreSQL vazio, pelo mesmo
/// <see cref="MigrationStartupService"/> da produção. O schema resultante precisa ser igual ao criado pelo
/// modelo (o que o resto da suíte usa via EnsureCreated) e o modelo não pode ter mudanças sem migration.
/// </summary>
public sealed class MigrationsEmBancoVazioTests : IAsyncLifetime
{
    private readonly string? _migrado = TestDatabaseProvider.CriarConnectionStringPostgres("cf_migrations");
    private readonly string? _peloModelo = TestDatabaseProvider.CriarConnectionStringPostgres("cf_modelo");

    private static ServiceProvider Provedor(string connectionString)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<AppDbContext>(o => o.UseNpgsql(connectionString, pg => pg.CommandTimeout(180)));
        return services.BuildServiceProvider();
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        foreach (var cs in new[] { _migrado, _peloModelo })
        {
            if (cs is null)
            {
                continue;
            }

            await using var provider = Provedor(cs);
            await using var scope = provider.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.EnsureDeletedAsync();
        }
    }

    [PostgresFact]
    public async Task MigrationStartupService_EmBancoVazio_AplicaTodasEGeraOMesmoSchemaDoModelo()
    {
        await using var provider = Provedor(_migrado!);
        var estado = new EstadoMigracoes();
        using var lifetime = new LifetimeDeTeste();
        var servico = new MigrationStartupService(
            provider.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<MigrationStartupService>.Instance,
            lifetime,
            estado);

        await servico.StartAsync(CancellationToken.None);
        lifetime.SinalizarInicio();
        await estado.AguardarAsync(CancellationToken.None).WaitAsync(TimeSpan.FromMinutes(5));

        estado.Situacao.Should().Be(SituacaoMigracoes.Concluidas);
        lifetime.PararFoiSolicitado.Should().BeFalse();

        await using (var scope = provider.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            (await db.Database.GetPendingMigrationsAsync()).Should().BeEmpty();
            (await db.Database.GetAppliedMigrationsAsync()).Should().Equal(db.Database.GetMigrations());
            db.Database.HasPendingModelChanges().Should().BeFalse("toda mudança de modelo precisa de migration");
        }

        await using (var modelo = Provedor(_peloModelo!))
        await using (var scope = modelo.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.EnsureCreatedAsync();
        }

        var schemaMigrado = await LerSchemaAsync(_migrado!);
        var schemaDoModelo = await LerSchemaAsync(_peloModelo!);
        schemaMigrado.Should().BeEquivalentTo(schemaDoModelo,
            "as migrations têm que produzir as mesmas tabelas, colunas, tipos e nulabilidade do modelo");
        schemaMigrado.Should().HaveCountGreaterThan(100);

        // Segunda inicialização: nada pendente, libera direto.
        var estado2 = new EstadoMigracoes();
        using var lifetime2 = new LifetimeDeTeste();
        await new MigrationStartupService(
            provider.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<MigrationStartupService>.Instance,
            lifetime2,
            estado2).StartAsync(CancellationToken.None);
        lifetime2.SinalizarInicio();
        await estado2.AguardarAsync(CancellationToken.None).WaitAsync(TimeSpan.FromMinutes(1));
        estado2.Situacao.Should().Be(SituacaoMigracoes.Concluidas);
    }

    [PostgresFact]
    public async Task Migrations_DownAteOZero_EUpDeNovo_FuncionamEmBancoVazio()
    {
        await using var provider = Provedor(_migrado!);
        await using var scope = provider.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var migrator = db.GetService<IMigrator>();

        await migrator.MigrateAsync();
        await migrator.MigrateAsync(Migration.InitialDatabase);
        (await db.Database.GetAppliedMigrationsAsync()).Should().BeEmpty();

        await migrator.MigrateAsync();
        (await db.Database.GetPendingMigrationsAsync()).Should().BeEmpty();
    }

    private static async Task<List<string>> LerSchemaAsync(string connectionString)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            """
            SELECT table_name || '.' || column_name || ':' || data_type || ':' || is_nullable
            FROM information_schema.columns
            WHERE table_schema = 'public' AND table_name <> '__EFMigrationsHistory'
            ORDER BY 1
            """, connection);
        var colunas = new List<string>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            colunas.Add(reader.GetString(0));
        }

        return colunas;
    }

    private sealed class LifetimeDeTeste : IHostApplicationLifetime, IDisposable
    {
        private readonly CancellationTokenSource _iniciado = new();
        private readonly CancellationTokenSource _parando = new();
        private readonly CancellationTokenSource _parado = new();

        public CancellationToken ApplicationStarted => _iniciado.Token;

        public CancellationToken ApplicationStopping => _parando.Token;

        public CancellationToken ApplicationStopped => _parado.Token;

        public bool PararFoiSolicitado { get; private set; }

        public void SinalizarInicio() => _iniciado.Cancel();

        public void StopApplication() => PararFoiSolicitado = true;

        public void Dispose()
        {
            _iniciado.Dispose();
            _parando.Dispose();
            _parado.Dispose();
        }
    }
}
