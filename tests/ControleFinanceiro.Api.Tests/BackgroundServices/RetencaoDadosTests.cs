using ControleFinanceiro.Api.Configuration;
using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Application.Common;
using ControleFinanceiro.Application.ImportacoesWhatsapp;
using ControleFinanceiro.Domain.ImportacoesWhatsapp;
using ControleFinanceiro.Infrastructure.Persistence;
using ControleFinanceiro.SharedKernel.Abstractions;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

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

        using (var preparo = factory.Services.CreateWorkspaceScope())
        {
            agora = preparo.ServiceProvider.GetRequiredService<IClock>().UtcNow;
            var db = preparo.ServiceProvider.GetRequiredService<AppDbContext>();
            var armazenamento = preparo.ServiceProvider.GetRequiredService<IFileStorage>();
            var familiaId = preparo.ServiceProvider.GetRequiredService<IOptions<AuthOptions>>().Value.DevelopmentFamiliaId;

            antiga = AuditTrailEntry.Create("Teste", Guid.NewGuid(), "Added", agora.AddDays(-366));
            recente = AuditTrailEntry.Create("Teste", Guid.NewGuid(), "Added", agora.AddDays(-364));
            db.AuditTrailEntries.AddRange(antiga, recente);

            importacaoAntiga = await CriarImportacaoAsync(armazenamento, familiaId);
            importacaoRecente = await CriarImportacaoAsync(armazenamento, familiaId);
            db.ImportacoesWhatsapp.AddRange(importacaoAntiga, importacaoRecente);
            await db.SaveChangesAsync();

            await AjustarCriacaoAsync(db, importacaoAntiga.Id, agora.AddDays(-91));
            await AjustarCriacaoAsync(db, importacaoRecente.Id, agora.AddDays(-89));
        }

        // O worker roda sem workspace: a limpeza precisa alcançar todas as famílias.
        using (var scope = factory.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<LimpezaPeriodicaService>().ExecutarAsync(CancellationToken.None);
        }

        using var verificacao = factory.Services.CreateWorkspaceScope();
        var dbVerificacao = verificacao.ServiceProvider.GetRequiredService<AppDbContext>();
        var storage = verificacao.ServiceProvider.GetRequiredService<IFileStorage>();
        var ids = await dbVerificacao.AuditTrailEntries.AsNoTracking().Where(a => a.EntityName == "Teste").Select(a => a.Id).ToListAsync();
        ids.Should().Contain(recente.Id).And.NotContain(antiga.Id);

        var abrirAntigo = () => storage.AbrirLeituraAsync(importacaoAntiga.CaminhoArquivo!, CancellationToken.None);
        await abrirAntigo.Should().ThrowAsync<FileNotFoundException>("o arquivo da importação antiga sai do armazenamento");
        await using (var conteudoRecente = await storage.AbrirLeituraAsync(importacaoRecente.CaminhoArquivo!, CancellationToken.None))
        {
            conteudoRecente.ReadByte().Should().Be('x');
        }

        var caminhos = await dbVerificacao.ImportacoesWhatsapp.AsNoTracking()
            .ToDictionaryAsync(i => i.Id, i => i.CaminhoArquivo);
        caminhos[importacaoAntiga.Id].Should().BeNull("a importação fica, só o arquivo é descartado");
        caminhos[importacaoRecente.Id].Should().Be(importacaoRecente.CaminhoArquivo);
    }

    private static async Task<ImportacaoWhatsapp> CriarImportacaoAsync(IFileStorage armazenamento, Guid familiaId)
    {
        var importacao = ImportacaoWhatsapp.CriarRecebida(
            TipoOrigemImportacaoWhatsapp.Pdf, "5511999999999", null, "fatura.pdf", null, "application/pdf");
        var gravado = await armazenamento.SaveAsync(
            new FileStorageRequest(familiaId, importacao.Id, "fatura.pdf", "application/pdf", Convert.ToBase64String("x"u8.ToArray())),
            CancellationToken.None);
        importacao.RegistrarArtefatoArmazenado(gravado.CaminhoArquivo);
        return importacao;
    }

    private static Task AjustarCriacaoAsync(AppDbContext db, Guid id, DateTime criadoEmUtc) =>
        db.ImportacoesWhatsapp.IgnoreQueryFilters().Where(i => i.Id == id)
            .ExecuteUpdateAsync(s => s.SetProperty(i => i.CreatedAtUtc, criadoEmUtc));
}
