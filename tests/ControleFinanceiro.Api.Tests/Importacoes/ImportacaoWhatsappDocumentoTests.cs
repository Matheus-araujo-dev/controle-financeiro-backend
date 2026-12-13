using System.Net;
using System.Text;
using ControleFinanceiro.Api.Configuration;
using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Application.ImportacoesWhatsapp;
using ControleFinanceiro.Domain.ImportacoesWhatsapp;
using ControleFinanceiro.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace ControleFinanceiro.Api.Tests.Importacoes;

/// <summary>UX-W-23: download autenticado do documento original de uma importação do WhatsApp.</summary>
public sealed class ImportacaoWhatsappDocumentoTests(CustomWebApplicationFactory factory) : IClassFixture<CustomWebApplicationFactory>
{
    [Fact]
    public async Task BaixarDocumento_DeveDevolverConteudoComCabecalhosSeguros()
    {
        await factory.ResetDatabaseAsync();
        var conteudo = Encoding.ASCII.GetBytes("%PDF-1.4 fatura");
        var id = await CriarImportacaoAsync("../../fatura \"marco\".pdf", "application/pdf", conteudo);
        using var client = factory.CreateClient();

        var resposta = await client.GetAsync($"/api/v1/importacoes-whatsapp/{id}/documento");

        resposta.StatusCode.Should().Be(HttpStatusCode.OK, await resposta.Content.ReadAsStringAsync());
        (await resposta.Content.ReadAsByteArrayAsync()).Should().Equal(conteudo);
        resposta.Content.Headers.ContentType!.MediaType.Should().Be("application/pdf");
        var disposicao = resposta.Content.Headers.ContentDisposition!;
        disposicao.DispositionType.Should().Be("attachment");
        (disposicao.FileNameStar ?? disposicao.FileName!.Trim('"')).Should().Be("fatura _marco_.pdf");
        resposta.Headers.GetValues("X-Content-Type-Options").Should().Contain("nosniff");
    }

    [Fact]
    public async Task BaixarDocumento_ComTipoNaoPermitido_DeveSairComoOctetStream()
    {
        await factory.ResetDatabaseAsync();
        var id = await CriarImportacaoAsync("pagina.html", "text/html", Encoding.UTF8.GetBytes("<script>alert(1)</script>"));
        using var client = factory.CreateClient();

        var resposta = await client.GetAsync($"/api/v1/importacoes-whatsapp/{id}/documento");

        resposta.StatusCode.Should().Be(HttpStatusCode.OK);
        resposta.Content.Headers.ContentType!.MediaType.Should().Be("application/octet-stream");
        resposta.Content.Headers.ContentDisposition!.DispositionType.Should().Be("attachment");
    }

    [Fact]
    public async Task BaixarDocumento_SemArquivoOuRemovidoPelaRetencao_DeveRetornar404()
    {
        await factory.ResetDatabaseAsync();
        var semArquivo = await CriarImportacaoAsync(null, null, null);
        var removido = await CriarImportacaoAsync("extrato.pdf", "application/pdf", Encoding.ASCII.GetBytes("%PDF"));
        using (var scope = factory.Services.CreateWorkspaceScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var importacao = await db.ImportacoesWhatsapp.FindAsync(removido);
            await scope.ServiceProvider.GetRequiredService<IFileStorage>().RemoverAsync(importacao!.CaminhoArquivo!, CancellationToken.None);
        }
        using var client = factory.CreateClient();

        var respostaSemArquivo = await client.GetAsync($"/api/v1/importacoes-whatsapp/{semArquivo}/documento");
        var respostaRemovido = await client.GetAsync($"/api/v1/importacoes-whatsapp/{removido}/documento");
        var respostaInexistente = await client.GetAsync($"/api/v1/importacoes-whatsapp/{Guid.NewGuid()}/documento");

        respostaSemArquivo.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await respostaSemArquivo.Content.ReadAsStringAsync()).Should().Contain(DocumentoImportacaoWhatsappResult.MensagemArquivoIndisponivel);
        respostaRemovido.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await respostaRemovido.Content.ReadAsStringAsync()).Should().Contain(DocumentoImportacaoWhatsappResult.MensagemArquivoIndisponivel);
        respostaInexistente.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task BaixarDocumento_DeOutraFamilia_DeveRetornar404()
    {
        await factory.ResetDatabaseAsync();
        Guid importacaoId;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var outra = Domain.Identidade.Familia.Criar("Outra família");
            db.Familias.Add(outra);
            await db.SaveChangesAsync();

            var importacao = ImportacaoWhatsapp.CriarRecebida(
                TipoOrigemImportacaoWhatsapp.Pdf, "5511988887777", null, "fatura.pdf", null, "application/pdf");
            importacao.AtribuirFamilia(outra.Id);
            var gravado = await scope.ServiceProvider.GetRequiredService<IFileStorage>().SaveAsync(
                new FileStorageRequest(outra.Id, importacao.Id, "fatura.pdf", "application/pdf", Convert.ToBase64String("%PDF"u8.ToArray())),
                CancellationToken.None);
            importacao.RegistrarArtefatoArmazenado(gravado.CaminhoArquivo);
            db.ImportacoesWhatsapp.Add(importacao);
            await db.SaveChangesAsync();
            importacaoId = importacao.Id;
        }
        using var client = factory.CreateClient();

        var resposta = await client.GetAsync($"/api/v1/importacoes-whatsapp/{importacaoId}/documento");

        resposta.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    private async Task<Guid> CriarImportacaoAsync(string? nomeArquivo, string? mimeType, byte[]? conteudo)
    {
        using var scope = factory.Services.CreateWorkspaceScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var familiaId = scope.ServiceProvider.GetRequiredService<IOptions<AuthOptions>>().Value.DevelopmentFamiliaId;
        var importacao = ImportacaoWhatsapp.CriarRecebida(
            conteudo is null ? TipoOrigemImportacaoWhatsapp.Texto : TipoOrigemImportacaoWhatsapp.Pdf,
            "5511999999999", conteudo is null ? "texto" : null, nomeArquivo, null, mimeType);
        if (conteudo is not null)
        {
            var gravado = await scope.ServiceProvider.GetRequiredService<IFileStorage>().SaveAsync(
                new FileStorageRequest(familiaId, importacao.Id, nomeArquivo!, mimeType!, Convert.ToBase64String(conteudo)),
                CancellationToken.None);
            importacao.RegistrarArtefatoArmazenado(gravado.CaminhoArquivo);
        }

        db.ImportacoesWhatsapp.Add(importacao);
        await db.SaveChangesAsync();
        return importacao.Id;
    }
}
