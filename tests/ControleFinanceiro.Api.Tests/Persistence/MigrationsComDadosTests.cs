using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace ControleFinanceiro.Api.Tests.Persistence;

/// <summary>
/// Rodada 2, etapa 2: as migrations de índice único rodam num banco que já tem dados — inclusive
/// os duplicados que o índice proíbe — sem falhar e sem apagar linha.
/// </summary>
public sealed class MigrationsComDadosTests : IAsyncLifetime
{
    private const string AntesDosIndices = "20261214015540_LgpdExpurgoFamiliaEAuditoria";
    private readonly string? _banco = TestDatabaseProvider.CriarConnectionStringPostgres("cf_migdados");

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
        if (_banco is null)
        {
            return;
        }

        await using var provider = Provedor(_banco);
        await using var scope = provider.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.EnsureDeletedAsync();
    }

    [PostgresFact]
    public async Task ComDuplicatas_MigraSemFalhar_DesfazSoOVinculoRepetidoEPulaOIndiceDeEmail()
    {
        await using var provider = Provedor(_banco!);
        await using var scope = provider.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync(AntesDosIndices);

        var familia = Guid.NewGuid();
        var outraFamilia = Guid.NewGuid();
        var conciliacao = Guid.NewGuid();
        var conciliacaoOutra = Guid.NewGuid();
        var movimentacao = Guid.NewGuid();
        var (primeiro, repetido, deOutraFamilia) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await ExecutarAsync(
            $"""
            INSERT INTO usuarios ("Id","GoogleSubject","Email","Nome","Ativo","CreatedAtUtc","UpdatedAtUtc") VALUES
              ('{Guid.NewGuid()}','sub-1','ana@example.com','Ana',true,now(),now()),
              ('{Guid.NewGuid()}','sub-2','Ana@Example.com','Ana 2',true,now(),now());
            INSERT INTO conciliacoes ("Id","NomeArquivo","Formato","DataInicio","DataFim","TotalItens","ItensConciliados","Status","CreatedAtUtc","UpdatedAtUtc","FamiliaId") VALUES
              ('{conciliacao}','a.ofx','Ofx','2026-01-01','2026-01-31',2,2,'Concluida',now(),now(),'{familia}'),
              ('{conciliacaoOutra}','b.ofx','Ofx','2026-01-01','2026-01-31',1,1,'Concluida',now(),now(),'{outraFamilia}');
            INSERT INTO itens_conciliacao ("Id","ConciliacaoId","Data","Descricao","Valor","StatusItem","MovimentacaoVinculadaId","CreatedAtUtc","UpdatedAtUtc","FamiliaId") VALUES
              ('{primeiro}','{conciliacao}','2026-01-05','PIX',-10,'Conciliado','{movimentacao}','2026-01-06T10:00:00Z',now(),'{familia}'),
              ('{repetido}','{conciliacao}','2026-01-05','PIX',-10,'Conciliado','{movimentacao}','2026-01-07T10:00:00Z',now(),'{familia}'),
              ('{deOutraFamilia}','{conciliacaoOutra}','2026-01-05','PIX',-10,'Conciliado','{movimentacao}','2026-01-08T10:00:00Z',now(),'{outraFamilia}');
            INSERT INTO api_keys ("Id","Nome","KeyHash","KeyPrefix","FamiliaId","Papel","Ativo","CreatedAtUtc","UpdatedAtUtc") VALUES
              ('{Guid.NewGuid()}','Antiga','{new string('a', 64)}','cfk_aaaa','{familia}','Agente',true,now(),now());
            """);

        await migrator.MigrateAsync();

        (await db.Database.GetPendingMigrationsAsync()).Should().BeEmpty();
        (await EscalarAsync<long>("SELECT COUNT(*) FROM usuarios")).Should().Be(2, "contas duplicadas não são fundidas nem apagadas");
        (await EscalarAsync<long>("SELECT COUNT(*) FROM pg_indexes WHERE indexname = 'UX_usuarios_Email_normalizado'"))
            .Should().Be(0, "com e-mails duplicados o índice único é pulado");
        (await EscalarAsync<long>("SELECT COUNT(*) FROM itens_conciliacao")).Should().Be(3);
        (await EscalarAsync<Guid?>($"SELECT \"MovimentacaoVinculadaId\" FROM itens_conciliacao WHERE \"Id\" = '{primeiro}'"))
            .Should().Be(movimentacao, "o vínculo mais antigo fica");
        (await EscalarAsync<Guid?>($"SELECT \"MovimentacaoVinculadaId\" FROM itens_conciliacao WHERE \"Id\" = '{repetido}'"))
            .Should().BeNull();
        (await EscalarAsync<Guid?>($"SELECT \"SugestaoMovimentacaoId\" FROM itens_conciliacao WHERE \"Id\" = '{repetido}'"))
            .Should().Be(movimentacao, "a movimentação fica como sugestão para a revisão");
        (await EscalarAsync<string>($"SELECT \"StatusItem\" FROM itens_conciliacao WHERE \"Id\" = '{repetido}'"))
            .Should().Be("Conciliado");
        (await EscalarAsync<Guid?>($"SELECT \"MovimentacaoVinculadaId\" FROM itens_conciliacao WHERE \"Id\" = '{deOutraFamilia}'"))
            .Should().Be(movimentacao, "o índice é por família");
        (await EscalarAsync<string>("SELECT \"Escopo\" FROM api_keys")).Should().Be("Legado");

        // O índice único de vínculo passou a valer.
        var novoVinculo = async () => await ExecutarAsync(
            $"UPDATE itens_conciliacao SET \"MovimentacaoVinculadaId\" = '{movimentacao}' WHERE \"Id\" = '{repetido}'");
        (await novoVinculo.Should().ThrowAsync<PostgresException>()).Which.SqlState.Should().Be(PostgresErrorCodes.UniqueViolation);
    }

    [PostgresFact]
    public async Task SemDuplicatas_CriaOIndiceUnicoDeEmail_QueIgnoraMaiusculas()
    {
        await using var provider = Provedor(_banco!);
        await using var scope = provider.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await db.GetService<IMigrator>().MigrateAsync();

        await ExecutarAsync(
            $"""INSERT INTO usuarios ("Id","GoogleSubject","Email","Nome","Ativo","CreatedAtUtc","UpdatedAtUtc") VALUES ('{Guid.NewGuid()}','sub-1','ana@example.com','Ana',true,now(),now())""");
        var duplicado = async () => await ExecutarAsync(
            $"""INSERT INTO usuarios ("Id","GoogleSubject","Email","Nome","Ativo","CreatedAtUtc","UpdatedAtUtc") VALUES ('{Guid.NewGuid()}','sub-2','ANA@example.com','Ana',true,now(),now())""");

        (await duplicado.Should().ThrowAsync<PostgresException>()).Which.SqlState.Should().Be(PostgresErrorCodes.UniqueViolation);
    }

    private async Task ExecutarAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(_banco);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private async Task<T?> EscalarAsync<T>(string sql)
    {
        await using var connection = new NpgsqlConnection(_banco);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        var valor = await command.ExecuteScalarAsync();
        return valor is null or DBNull ? default : (T)valor;
    }
}
