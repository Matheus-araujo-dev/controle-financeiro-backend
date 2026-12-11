using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ControleFinanceiro.Api.Tests.Infrastructure;
using FluentAssertions;

namespace ControleFinanceiro.Api.Tests.Security;

public sealed class PapelEscritaFilterTests(CustomWebApplicationFactory factory)
    : IClassFixture<CustomWebApplicationFactory>
{
    private HttpClient ClienteComPapel(string papel)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Debug-Papel", papel);
        return client;
    }

    [Fact]
    public async Task Visualizador_NaoPodeGravar_MasPodeConsultar()
    {
        await factory.ResetDatabaseAsync();
        using var client = ClienteComPapel("Visualizador");

        var escrita = await client.PostAsJsonAsync("/api/v1/pessoas", new { nome = "Fornecedor", tipoPessoa = "Juridica" });
        escrita.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var erro = await escrita.Content.ReadFromJsonAsync<JsonElement>();
        erro.GetProperty("code").GetString().Should().Be("PERMISSAO_INSUFICIENTE");

        var exclusao = await client.DeleteAsync($"/api/v1/transferencias/{Guid.NewGuid()}");
        exclusao.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var leitura = await client.GetAsync("/api/v1/pessoas");
        leitura.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Visualizador_PodeUsarEndpointsLiberados()
    {
        await factory.ResetDatabaseAsync();
        using var client = ClienteComPapel("Visualizador");

        var resposta = await client.PostAsJsonAsync("/api/v1/bootstrap/echo", new { message = "oi" });

        resposta.StatusCode.Should().NotBe(HttpStatusCode.Forbidden);
    }

    [Theory]
    [InlineData("Membro", true)]
    [InlineData("Administrador", false)]
    public async Task FecharMes_ExigeAdministrador(string papel, bool bloqueado)
    {
        await factory.ResetDatabaseAsync();
        using var client = ClienteComPapel(papel);

        var resposta = await client.PostAsync("/api/v1/fechamentos/2020-01/fechar", null);

        (resposta.StatusCode == HttpStatusCode.Forbidden).Should().Be(bloqueado);
    }

    [Fact]
    public async Task Membro_PodeGravar()
    {
        await factory.ResetDatabaseAsync();
        using var client = ClienteComPapel("Membro");

        var escrita = await client.PostAsJsonAsync("/api/v1/pessoas", new { nome = "Fornecedor", tipoPessoa = "Juridica" });

        escrita.StatusCode.Should().NotBe(HttpStatusCode.Forbidden);
    }
}
