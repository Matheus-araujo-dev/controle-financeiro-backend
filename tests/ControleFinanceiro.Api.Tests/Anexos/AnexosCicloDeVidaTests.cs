using System.Net;
using System.Net.Http.Headers;
using System.Text;
using ControleFinanceiro.Api.Tests.Financeiro;
using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Contracts.Anexos;
using FluentAssertions;

namespace ControleFinanceiro.Api.Tests.Anexos;

/// <summary>TST-06: listar, baixar e excluir anexos pela API, incluindo os caminhos de 404 e de recusa.</summary>
public sealed class AnexosCicloDeVidaTests(CustomWebApplicationFactory factory) : IClassFixture<CustomWebApplicationFactory>
{
    private static readonly byte[] PdfMinimo = Encoding.ASCII.GetBytes("%PDF-1.4\n1 0 obj<<>>endobj\ntrailer<<>>\n%%EOF");

    private static MultipartFormDataContent Formulario(byte[] conteudo, string nome, string mime)
    {
        var arquivo = new ByteArrayContent(conteudo);
        arquivo.Headers.ContentType = new MediaTypeHeaderValue(mime);
        return new MultipartFormDataContent { { arquivo, "arquivo", nome } };
    }

    private static async Task<(HttpClient Client, Guid ContaId)> PrepararAsync(CustomWebApplicationFactory factory)
    {
        await factory.ResetDatabaseAsync();
        var client = factory.CreateClient();
        var f = await FinancialFixtureSeed.CreateAsync(client);
        var hoje = DateOnly.FromDateTime(DateTime.Today);
        var conta = await client.CriarContaPagarAsync(ApiTestClient.NovaContaPagar(f, 10m, hoje, hoje.AddDays(5), "Conta com anexos"));
        return (client, conta.Id);
    }

    [Fact]
    public async Task Listar_Baixar_Excluir_CicloCompleto()
    {
        var (client, contaId) = await PrepararAsync(factory);
        using var _ = client;

        (await client.ObterAsync<AnexoResponse[]>($"/api/v1/anexos/contas-pagar/{contaId}")).Should().BeEmpty();

        var criado = await (await client.PostAsync($"/api/v1/anexos/contas-pagar/{contaId}",
            Formulario(PdfMinimo, "boleto.pdf", "application/pdf"))).LerAsync<AnexoResponse>();
        criado.NomeArquivo.Should().Be("boleto.pdf");
        criado.MimeType.Should().Be("application/pdf");
        criado.TamanhoBytes.Should().Be(PdfMinimo.Length);
        criado.UrlConteudo.Should().EndWith($"/anexos/{criado.Id}/conteudo");

        var lista = await client.ObterAsync<AnexoResponse[]>($"/api/v1/anexos/contas-pagar/{contaId}");
        lista.Should().ContainSingle().Which.Id.Should().Be(criado.Id);

        var download = await client.GetAsync($"/api/v1/anexos/{criado.Id}/conteudo");
        download.StatusCode.Should().Be(HttpStatusCode.OK);
        download.Content.Headers.ContentType!.MediaType.Should().Be("application/pdf");
        (await download.Content.ReadAsByteArrayAsync()).Should().Equal(PdfMinimo);

        var excluir = await client.DeleteAsync($"/api/v1/anexos/contas-pagar/{contaId}/{criado.Id}");
        excluir.StatusCode.Should().Be(HttpStatusCode.NoContent);

        (await client.ObterAsync<AnexoResponse[]>($"/api/v1/anexos/contas-pagar/{contaId}")).Should().BeEmpty();
        (await client.GetAsync($"/api/v1/anexos/{criado.Id}/conteudo")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await client.DeleteAsync($"/api/v1/anexos/contas-pagar/{contaId}/{criado.Id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Excluir_ComEntidadeDiferenteDaDoAnexo_Retorna404ENaoApaga()
    {
        var (client, contaId) = await PrepararAsync(factory);
        using var _ = client;
        var criado = await (await client.PostAsync($"/api/v1/anexos/contas-pagar/{contaId}",
            Formulario(PdfMinimo, "boleto.pdf", "application/pdf"))).LerAsync<AnexoResponse>();

        var excluir = await client.DeleteAsync($"/api/v1/anexos/contas-pagar/{Guid.NewGuid()}/{criado.Id}");

        excluir.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await client.GetAsync($"/api/v1/anexos/{criado.Id}/conteudo")).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Listar_EntidadeInexistente_Retorna404()
    {
        var (client, _) = await PrepararAsync(factory);
        using var __ = client;

        (await client.GetAsync($"/api/v1/anexos/contas-pagar/{Guid.NewGuid()}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await client.GetAsync($"/api/v1/anexos/{Guid.NewGuid()}/conteudo")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Adicionar_SemArquivoOuVazioOuTipoNaoPermitido_Retorna400()
    {
        var (client, contaId) = await PrepararAsync(factory);
        using var _ = client;
        var url = $"/api/v1/anexos/contas-pagar/{contaId}";

        (await client.PostAsync(url, new MultipartFormDataContent { { new StringContent("x"), "outro" } }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await client.PostAsync(url, Formulario([], "vazio.pdf", "application/pdf")))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await client.PostAsync(url, Formulario(Encoding.ASCII.GetBytes("MZ executavel"), "virus.exe", "application/x-msdownload")))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);

        (await client.ObterAsync<AnexoResponse[]>(url)).Should().BeEmpty();
    }
}
