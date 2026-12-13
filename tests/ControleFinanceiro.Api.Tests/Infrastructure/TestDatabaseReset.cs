using ControleFinanceiro.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;

namespace ControleFinanceiro.Api.Tests.Infrastructure;

/// <summary>
/// Limpa o banco PostgreSQL de uma fábrica de teste sem recriar o schema: um único TRUNCATE ... RESTART
/// IDENTITY CASCADE sobre todas as tabelas de dados. Ficam de fora o histórico de migrations, as chaves do
/// Data Protection (o host as mantém em memória) e as tabelas com seed no modelo (HasData), cujas linhas são
/// conferidas: se algum teste as alterou, o schema é recriado.
/// </summary>
internal static class TestDatabaseReset
{
    public static async Task TruncarAsync(AppDbContext dbContext)
    {
        // O modelo de runtime não guarda HasData; o de design-time sim.
        var modelo = dbContext.GetService<IDesignTimeModel>().Model;
        var tabelasComSeed = modelo.GetEntityTypes()
            .Where(entityType => entityType.GetSeedData().Any())
            .Select(entityType => (Tabela: entityType.GetTableName()!, Linhas: entityType.GetSeedData().Count()))
            .ToArray();

        var preservadas = new HashSet<string>(StringComparer.Ordinal)
        {
            "__EFMigrationsHistory",
            dbContext.Model.FindEntityType(typeof(Microsoft.AspNetCore.DataProtection.EntityFrameworkCore.DataProtectionKey))!.GetTableName()!,
        };
        foreach (var (tabela, _) in tabelasComSeed)
        {
            preservadas.Add(tabela);
        }

        var tabelas = await dbContext.Database
            .SqlQueryRaw<string>(
                "SELECT quote_ident(schemaname) || '.' || quote_ident(tablename) AS \"Value\" FROM pg_tables " +
                "WHERE schemaname NOT IN ('pg_catalog', 'information_schema')")
            .ToListAsync();

        var paraTruncar = tabelas
            .Where(nomeQualificado => !preservadas.Contains(NomeSemSchema(nomeQualificado)))
            .ToArray();

        if (paraTruncar.Length > 0)
        {
#pragma warning disable EF1002 // nomes vêm do catálogo do próprio banco, já com quote_ident.
            await dbContext.Database.ExecuteSqlRawAsync(
                $"TRUNCATE TABLE {string.Join(", ", paraTruncar)} RESTART IDENTITY CASCADE");
#pragma warning restore EF1002
        }

        foreach (var (tabela, linhas) in tabelasComSeed)
        {
#pragma warning disable EF1002 // nome da tabela vem do modelo do EF.
            var atual = await dbContext.Database
                .SqlQueryRaw<int>($"SELECT COUNT(*)::int AS \"Value\" FROM \"{tabela}\"")
                .SingleAsync();
#pragma warning restore EF1002
            if (atual != linhas)
            {
                await dbContext.Database.EnsureDeletedAsync();
                await dbContext.Database.EnsureCreatedAsync();
                return;
            }
        }
    }

    private static string NomeSemSchema(string nomeQualificado)
    {
        var semSchema = nomeQualificado[(nomeQualificado.IndexOf('.', StringComparison.Ordinal) + 1)..];
        return semSchema.Trim('"');
    }
}
