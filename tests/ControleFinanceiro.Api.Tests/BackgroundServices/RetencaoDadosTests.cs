using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Application.Common;
using ControleFinanceiro.Domain.ImportacoesWhatsapp;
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
        DateTime agora;
        AuditTrailEntry antiga, recente;
        ImportacaoWhatsapp importacaoAntiga, importacaoRecente;
        string arquivoAntigo, arquivoRecente;

        using (var preparo = factory.Services.CreateWorkspaceScope())
        {
            agora = preparo.ServiceProvider.GetRequiredService<IClock>().UtcNow;
            var db = preparo.ServiceProvider.GetRequiredService<AppDbContext>();
            var raiz = preparo.ServiceProvider.GetRequiredService<IWebHostEnvironment>().ContentRootPath;

            antiga = AuditTrailEntry.Create("Teste", Guid.NewGuid(), "Added", agora.AddDays(-366));
            recente = AuditTrailEntry.Create("Teste", Guid.NewGuid(), "Added", agora.AddDays(-364));
            db.AuditTrailEntries.AddRange(antiga, recente);

            (importacaoAntiga, arquivoAntigo) = CriarImportacao(raiz);
            (importacaoRecente, arquivoRecente) = CriarImportacao(raiz);
            db.ImportacoesWhatsapp.AddRange(importacaoAntiga, importacaoRecente);
            await db.SaveChangesAsync();

            await AjustarCriacaoAsync(db, importacaoAntiga.Id, agora.AddDays(-91));
            await AjustarCriacaoAsync(db, importacaoRecente.Id, agora.AddDays(-89));
        }

        try
        {
            // O worker roda sem workspace: a limpeza precisa alcançar todas as famílias.
            using (var scope = factory.Services.CreateScope())
            {
                await scope.ServiceProvider.GetRequiredService<LimpezaPeriodicaService>().ExecutarAsync(CancellationToken.None);
            }

            using var verificacao = factory.Services.CreateWorkspaceScope();
            var dbVerificacao = verificacao.ServiceProvider.GetRequiredService<AppDbContext>();
            var ids = await dbVerificacao.AuditTrailEntries.AsNoTracking().Where(a => a.EntityName == "Teste").Select(a => a.Id).ToListAsync();
            ids.Should().Contain(recente.Id).And.NotContain(antiga.Id);

            File.Exists(arquivoAntigo).Should().BeFalse();
            File.Exists(arquivoRecente).Should().BeTrue();
            var caminhos = await dbVerificacao.ImportacoesWhatsapp.AsNoTracking()
                .ToDictionaryAsync(i => i.Id, i => i.CaminhoArquivo);
            caminhos[importacaoAntiga.Id].Should().BeNull("a importação fica, só o arquivo é descartado");
            caminhos[importacaoRecente.Id].Should().NotBeNull();
        }
        finally
        {
            foreach (var arquivo in new[] { arquivoAntigo, arquivoRecente })
            {
                var dir = Path.GetDirectoryName(arquivo)!;
                if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
            }
        }
    }

    private static (ImportacaoWhatsapp Importacao, string CaminhoAbsoluto) CriarImportacao(string raiz)
    {
        var relativo = Path.Combine("App_Data", "importacoes-whatsapp", Guid.NewGuid().ToString("N"), "fatura.pdf");
        var absoluto = Path.Combine(raiz, relativo);
        Directory.CreateDirectory(Path.GetDirectoryName(absoluto)!);
        File.WriteAllText(absoluto, "x");
        var importacao = ImportacaoWhatsapp.CriarRecebida(
            TipoOrigemImportacaoWhatsapp.Pdf, "5511999999999", null, "fatura.pdf", relativo.Replace('\\', '/'), "application/pdf");
        return (importacao, absoluto);
    }

    private static Task AjustarCriacaoAsync(AppDbContext db, Guid id, DateTime criadoEmUtc) =>
        db.ImportacoesWhatsapp.IgnoreQueryFilters().Where(i => i.Id == id)
            .ExecuteUpdateAsync(s => s.SetProperty(i => i.CreatedAtUtc, criadoEmUtc));
}
