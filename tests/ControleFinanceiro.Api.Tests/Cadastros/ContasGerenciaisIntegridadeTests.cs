using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ControleFinanceiro.Api.Tests.Financeiro;
using ControleFinanceiro.Api.Tests.Infrastructure;
using FluentAssertions;

namespace ControleFinanceiro.Api.Tests.Cadastros;

/// <summary>INT-43 e INT-44: hierarquia e código das contas gerenciais.</summary>
public sealed class ContasGerenciaisIntegridadeTests(CustomWebApplicationFactory factory)
    : IClassFixture<CustomWebApplicationFactory>
{
    private static object Conta(string? codigo, string descricao, string tipo = "Despesa", Guid? contaPaiId = null) => new
    {
        codigo, descricao, tipo, contaPaiId, ativo = true, ehPadraoRecebimentoFaturaCartao = false
    };

    private static async Task<(Guid Id, string? Codigo)> CriarAsync(HttpClient client, object conta)
    {
        var response = await client.PostAsJsonAsync("/api/v1/contas-gerenciais", conta);
        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        var json = await response.Content.ReadFromJsonAsync<JsonElement>();
        return (json.GetProperty("id").GetGuid(), json.GetProperty("codigo").GetString());
    }

    [Fact]
    public async Task EditarSemCodigo_MantemOCodigoAtual_ECodigoRepetidoRetorna400()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var raiz = await CriarAsync(client, Conta("1", "Moradia"));
        var filha = await CriarAsync(client, Conta("1.1.2", "Condomínio", contaPaiId: raiz.Id));

        var editar = await client.PutAsJsonAsync($"/api/v1/contas-gerenciais/{filha.Id}", Conta(null, "Condomínio do prédio", contaPaiId: raiz.Id));
        editar.StatusCode.Should().Be(HttpStatusCode.OK, await editar.Content.ReadAsStringAsync());
        (await editar.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("codigo").GetString().Should().Be("1.1.2");

        var repetida = await client.PostAsJsonAsync("/api/v1/contas-gerenciais", Conta("1.1.2", "Outra"));
        repetida.StatusCode.Should().Be(HttpStatusCode.BadRequest, await repetida.Content.ReadAsStringAsync());

        var raizNova = await CriarAsync(client, Conta(null, "Lazer"));
        raizNova.Codigo.Should().Be("2");
    }

    [Fact]
    public async Task ContaComLancamentos_NaoViraContaPai_EContaComFilhosNaoMudaDeTipo()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        (await client.PostAsJsonAsync("/api/v1/contas-pagar", new
        {
            dataEmissao = "2026-04-04", recebedorId = fixture.RecebedorId, dataVencimento = "2026-04-25",
            formaPagamentoId = fixture.FormaPagamentoManualId, valorOriginal = 50m, quantidadeParcelas = 1,
            descricao = "Feira", rateios = new[] { new { contaGerencialId = fixture.ContaGerencialDespesaId, valor = 50m } }
        })).StatusCode.Should().Be(HttpStatusCode.Created);

        var filhaDeContaComLancamento = await client.PostAsJsonAsync("/api/v1/contas-gerenciais",
            Conta("DESP.1", "Feira", contaPaiId: fixture.ContaGerencialDespesaId));
        filhaDeContaComLancamento.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var pai = await CriarAsync(client, Conta("9", "Casa"));
        await CriarAsync(client, Conta("9.1", "Reforma", contaPaiId: pai.Id));
        var mudarTipo = await client.PutAsJsonAsync($"/api/v1/contas-gerenciais/{pai.Id}", Conta("9", "Casa", tipo: "Receita"));
        mudarTipo.StatusCode.Should().Be(HttpStatusCode.BadRequest, await mudarTipo.Content.ReadAsStringAsync());
    }
}
