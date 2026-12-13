using System.Net;
using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Application.FinanceAI;
using ControleFinanceiro.Application.ImportacoesWhatsapp;
using ControleFinanceiro.Infrastructure.Armazenamento;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using ControleFinanceiro.Api.Configuration;

namespace ControleFinanceiro.Api.Tests.FinanceAI;

/// <summary>
/// ARQ-02: arquivos do agente e das importações ficam no banco (PostgreSQL nos testes) e são
/// lidos em blocos; o link anônimo do agente continua funcionando sem workspace.
/// </summary>
public sealed class ArquivosAgenteBancoTests(CustomWebApplicationFactory factory) : IClassFixture<CustomWebApplicationFactory>
{
    [Fact]
    public async Task ArquivoDoAgente_MaiorQueUmBloco_BaixaPeloLinkAnonimo()
    {
        await factory.ResetDatabaseAsync();
        var conteudo = new byte[(int)(ArquivosBanco.TamanhoBlocoPadrao * 2.5)];
        Random.Shared.NextBytes(conteudo);

        AgentFileOutput saida;
        await using (var escopo = factory.Services.CreateWorkspaceAsyncScope())
        {
            var familiaId = factory.Services.GetRequiredService<IOptions<AuthOptions>>().Value.DevelopmentFamiliaId;
            saida = await escopo.ServiceProvider.GetRequiredService<IAgentFileService>()
                .SalvarAsync(familiaId, "relatório.pdf", "application/pdf", conteudo, CancellationToken.None);
        }

        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = null;
        var resposta = await client.GetAsync(saida.Url);

        resposta.StatusCode.Should().Be(HttpStatusCode.OK);
        (await resposta.Content.ReadAsByteArrayAsync()).Should().Equal(conteudo);
        (await client.GetAsync(saida.Url.Replace("relat", "outro"))).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task ArquivoDeImportacao_GravadoNoBanco_LidoEmBlocosERemovido()
    {
        await factory.ResetDatabaseAsync();
        var conteudo = new byte[ArquivosBanco.TamanhoBlocoPadrao + 123];
        Random.Shared.NextBytes(conteudo);
        var familiaId = factory.Services.GetRequiredService<IOptions<AuthOptions>>().Value.DevelopmentFamiliaId;

        await using var escopo = factory.Services.CreateWorkspaceAsyncScope();
        var storage = escopo.ServiceProvider.GetRequiredService<IFileStorage>();
        var resultado = await storage.SaveAsync(
            new FileStorageRequest(familiaId, Guid.NewGuid(), "extrato.pdf", "application/pdf", Convert.ToBase64String(conteudo)),
            CancellationToken.None);

        await using (var stream = await storage.AbrirLeituraAsync(resultado.CaminhoArquivo, CancellationToken.None))
        {
            using var memoria = new MemoryStream();
            await stream.CopyToAsync(memoria);
            memoria.ToArray().Should().Equal(conteudo);
        }

        await storage.RemoverAsync(resultado.CaminhoArquivo, CancellationToken.None);
        var abrir = () => storage.AbrirLeituraAsync(resultado.CaminhoArquivo, CancellationToken.None);
        await abrir.Should().ThrowAsync<FileNotFoundException>();
    }
}
