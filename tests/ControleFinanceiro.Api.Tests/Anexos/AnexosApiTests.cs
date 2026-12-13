using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using ControleFinanceiro.Api.Tests.Financeiro;
using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Domain.Anexos;
using ControleFinanceiro.Infrastructure.Armazenamento;
using ControleFinanceiro.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ControleFinanceiro.Api.Tests.Anexos;

/// <summary>ARQ-07: o anexo guarda o arquivo com o próprio Id e confere a assinatura do conteúdo. ARQ-02: o conteúdo fica no banco.</summary>
public sealed class AnexosApiTests(CustomWebApplicationFactory factory) : IClassFixture<CustomWebApplicationFactory>
{
    private static readonly byte[] PdfMinimo = Encoding.ASCII.GetBytes("%PDF-1.4\n1 0 obj<<>>endobj\ntrailer<<>>\n%%EOF");

    private static MultipartFormDataContent Formulario(byte[] conteudo, string nome, string mime)
    {
        var arquivo = new ByteArrayContent(conteudo);
        arquivo.Headers.ContentType = new MediaTypeHeaderValue(mime);
        return new MultipartFormDataContent { { arquivo, "arquivo", nome } };
    }

    private static async Task<Guid> CriarContaAsync(HttpClient client, FinancialFixtureSeed.FixtureIds f)
    {
        var resposta = await client.PostAsJsonAsync("/api/v1/contas-pagar", new
        {
            dataEmissao = DateTime.UtcNow.ToString("yyyy-MM-dd"),
            dataVencimento = DateTime.UtcNow.AddDays(5).ToString("yyyy-MM-dd"),
            recebedorId = f.RecebedorId,
            formaPagamentoId = f.FormaPagamentoManualId,
            valorOriginal = 10m,
            quantidadeParcelas = 1,
            descricao = "Conta com anexo",
            rateios = new[] { new { contaGerencialId = f.ContaGerencialDespesaId, valor = 10m } }
        });
        resposta.EnsureSuccessStatusCode();
        return (await resposta.Content.ReadFromJsonAsync<JsonObject>())!["id"]!.GetValue<Guid>();
    }

    [Fact]
    public async Task Adicionar_ConteudoQueNaoCorrespondeAoTipo_Recusa()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        var contaId = await CriarContaAsync(client, fixture);

        var resposta = await client.PostAsync(
            $"/api/v1/anexos/contas-pagar/{contaId}",
            Formulario(Encoding.UTF8.GetBytes("<html>não sou png</html>"), "foto.png", "image/png"));

        resposta.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Adicionar_Pdf_GravaNaPastaDoProprioAnexo()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        var contaId = await CriarContaAsync(client, fixture);

        var resposta = await client.PostAsync(
            $"/api/v1/anexos/contas-pagar/{contaId}",
            Formulario(PdfMinimo, "boleto.pdf", "application/pdf"));

        resposta.StatusCode.Should().Be(HttpStatusCode.Created, await resposta.Content.ReadAsStringAsync());
        var anexoId = (await resposta.Content.ReadFromJsonAsync<JsonObject>())!["id"]!.GetValue<Guid>();

        await using var escopo = factory.Services.CreateWorkspaceAsyncScope();
        var db = escopo.ServiceProvider.GetRequiredService<IAppDbContext>();
        var anexo = await db.Anexos.AsNoTracking().SingleAsync(a => a.Id == anexoId);
        anexo.CaminhoArquivo.Should().Contain(anexoId.ToString("N"));

        var conteudo = await client.GetByteArrayAsync($"/api/v1/anexos/{anexoId}/conteudo");
        conteudo.Should().Equal(PdfMinimo);
    }

    [Fact]
    public async Task Adicionar_GuardaConteudoNoBanco_BaixaComRangeEExcluirApagaConteudo()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        var contaId = await CriarContaAsync(client, fixture);

        var resposta = await client.PostAsync(
            $"/api/v1/anexos/contas-pagar/{contaId}",
            Formulario(PdfMinimo, "boleto.pdf", "application/pdf"));
        resposta.StatusCode.Should().Be(HttpStatusCode.Created, await resposta.Content.ReadAsStringAsync());
        var anexoId = (await resposta.Content.ReadFromJsonAsync<JsonObject>())!["id"]!.GetValue<Guid>();

        // ARQ-02: o conteúdo fica no PostgreSQL, não no disco efêmero do container.
        await using (var escopo = factory.Services.CreateWorkspaceAsyncScope())
        {
            var db = escopo.ServiceProvider.GetRequiredService<AppDbContext>();
            (await db.Anexos.AsNoTracking().SingleAsync(a => a.Id == anexoId)).CaminhoArquivo.Should().Be($"banco:{anexoId:N}");
            var arquivo = await db.Set<ArquivoArmazenado>().AsNoTracking()
                .Where(a => a.Id == anexoId)
                .Select(a => new { a.TamanhoBytes, a.Categoria })
                .SingleAsync();
            arquivo.TamanhoBytes.Should().Be(PdfMinimo.Length);
            arquivo.Categoria.Should().Be(CategoriaArquivo.Anexo);
        }

        using var pedidoParcial = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/anexos/{anexoId}/conteudo");
        pedidoParcial.Headers.Range = new RangeHeaderValue(5, 9);
        var parcial = await client.SendAsync(pedidoParcial);
        parcial.StatusCode.Should().Be(HttpStatusCode.PartialContent);
        (await parcial.Content.ReadAsByteArrayAsync()).Should().Equal(PdfMinimo[5..10]);

        var exclusao = await client.DeleteAsync($"/api/v1/anexos/contas-pagar/{contaId}/{anexoId}");
        exclusao.StatusCode.Should().Be(HttpStatusCode.NoContent);

        await using (var escopo = factory.Services.CreateWorkspaceAsyncScope())
        {
            var db = escopo.ServiceProvider.GetRequiredService<AppDbContext>();
            (await db.Set<ArquivoArmazenado>().IgnoreQueryFilters().AnyAsync(a => a.Id == anexoId)).Should().BeFalse();
        }
    }

    [Fact]
    public async Task ObterConteudo_ArquivoPerdidoNoDiscoAntigo_Responde404Amigavel()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        var contaId = await CriarContaAsync(client, fixture);

        Guid anexoId;
        await using (var escopo = factory.Services.CreateWorkspaceAsyncScope())
        {
            // Registro de antes do ARQ-02: o arquivo estava no disco do container e sumiu no deploy.
            var db = escopo.ServiceProvider.GetRequiredService<IAppDbContext>();
            var anexo = Anexo.Criar(
                "boleto.pdf", "App_Data/anexos/legado/legado/boleto.pdf", "application/pdf", 10,
                new string('a', 64), OrigemAnexo.Manual, null, null);
            anexo.Vincular(TipoEntidadeAnexo.ContaPagar, contaId);
            db.Anexos.Add(anexo);
            await db.SaveChangesAsync(CancellationToken.None);
            anexoId = anexo.Id;
        }

        var resposta = await client.GetAsync($"/api/v1/anexos/{anexoId}/conteudo");

        resposta.StatusCode.Should().Be(HttpStatusCode.NotFound);
        var corpo = await resposta.Content.ReadFromJsonAsync<JsonObject>();
        corpo!["message"]!.GetValue<string>().Should().Contain("não está mais disponível");

        var lista = await client.GetFromJsonAsync<JsonArray>($"/api/v1/anexos/contas-pagar/{contaId}");
        lista!.Should().ContainSingle();
    }
}
