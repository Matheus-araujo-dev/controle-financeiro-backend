using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Application.Common;
using ControleFinanceiro.Infrastructure.Persistence;
using ControleFinanceiro.SharedKernel.Abstractions;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ControleFinanceiro.Api.Tests.BackgroundServices;

/// <summary>SEG-11 e SEG-38: a limpeza diária aplica a retenção de auditoria (365 dias) e de arquivos de importação (90 dias).</summary>
public sealed class RetencaoDadosTests(CustomWebApplicationFactory factory) : IClassFixture<CustomWebApplicationFactory>
{
    [Fact]
    public async Task LimpezaPeriodica_DeveApagarAuditoriaEArquivosDeImportacaoForaDoPrazo()
    {
        await factory.ResetDatabaseAsync();
        using var scope = factory.Services.CreateWorkspaceScope();
        var agora = scope.ServiceProvider.GetRequiredService<IClock>().UtcNow;
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var antiga = AuditTrailEntry.Create("Teste", Guid.NewGuid(), "Added", agora.AddDays(-366));
        var recente = AuditTrailEntry.Create("Teste", Guid.NewGuid(), "Added", agora.AddDays(-364));
        db.AuditTrailEntries.AddRange(antiga, recente);
        await db.SaveChangesAsync();

        var raiz = Path.Combine(scope.ServiceProvider.GetRequiredService<IWebHostEnvironment>().ContentRootPath, "App_Data", "importacoes-whatsapp");
        var dirAntigo = CriarArquivo(raiz, agora.AddDays(-91));
        var dirRecente = CriarArquivo(raiz, agora.AddDays(-89));

        try
        {
            await scope.ServiceProvider.GetRequiredService<LimpezaPeriodicaService>().ExecutarAsync(CancellationToken.None);

            var ids = await db.AuditTrailEntries.AsNoTracking().Where(a => a.EntityName == "Teste").Select(a => a.Id).ToListAsync();
            ids.Should().Contain(recente.Id).And.NotContain(antiga.Id);
            Directory.Exists(dirAntigo).Should().BeFalse();
            Directory.Exists(dirRecente).Should().BeTrue();
        }
        finally
        {
            if (Directory.Exists(dirRecente)) Directory.Delete(dirRecente, recursive: true);
            if (Directory.Exists(dirAntigo)) Directory.Delete(dirAntigo, recursive: true);
        }
    }

    private static string CriarArquivo(string raiz, DateTime gravadoEmUtc)
    {
        var dir = Path.Combine(raiz, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var arquivo = Path.Combine(dir, "fatura.pdf");
        File.WriteAllText(arquivo, "x");
        File.SetLastWriteTimeUtc(arquivo, gravadoEmUtc);
        Directory.SetLastWriteTimeUtc(dir, gravadoEmUtc);
        return dir;
    }
}
