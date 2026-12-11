using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ControleFinanceiro.Api.Tests.Infrastructure;
using FluentAssertions;

namespace ControleFinanceiro.Api.Tests.Financeiro;

public sealed class ErrosDeNegocioTests(CustomWebApplicationFactory factory)
    : IClassFixture<CustomWebApplicationFactory>
{
    [Fact]
    public async Task PausarRecorrenciaInexistente_DeveRetornar404ComMotivo()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();

        var resposta = await client.PostAsync($"/api/v1/recorrencias/{Guid.NewGuid()}/pausar", null);

        resposta.StatusCode.Should().Be(HttpStatusCode.NotFound);
        var erro = await resposta.Content.ReadFromJsonAsync<JsonElement>();
        erro.GetProperty("code").GetString().Should().Be("NOT_FOUND");
        erro.GetProperty("message").GetString().Should().Be("Recorrência não encontrada.");
    }

    [Fact]
    public async Task FecharMesJaFechado_DeveRetornar422ComMotivo()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();

        var primeira = await client.PostAsync("/api/v1/fechamentos/2020-01/fechar", null);
        primeira.StatusCode.Should().Be(HttpStatusCode.OK);

        var segunda = await client.PostAsync("/api/v1/fechamentos/2020-01/fechar", null);

        segunda.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        var erro = await segunda.Content.ReadFromJsonAsync<JsonElement>();
        erro.GetProperty("code").GetString().Should().Be("BUSINESS_RULE");
        erro.GetProperty("message").GetString().Should().Be("O mês já está fechado.");
    }
}
