using System.Net;
using System.Net.Http.Json;
using ControleFinanceiro.Api.Tests.Financeiro;
using ControleFinanceiro.Api.Tests.Infrastructure;
using FluentAssertions;

namespace ControleFinanceiro.Api.Tests.Cadastros;

/// <summary>LOG-30: contas gerenciais padrão da pessoa precisam existir, ser lançáveis e do tipo certo.</summary>
public sealed class PessoaContasGerenciaisPadraoTests(CustomWebApplicationFactory factory) : IClassFixture<CustomWebApplicationFactory>
{
    [Fact]
    public async Task Criar_ContaDespesaInexistente_Retorna400()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();

        var resposta = await client.PostAsJsonAsync("/api/v1/pessoas", Pessoa("Inexistente", Guid.NewGuid(), null));

        resposta.StatusCode.Should().Be(HttpStatusCode.BadRequest, await resposta.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Criar_ContaDeReceitaComoDespesaPadrao_Retorna400()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);

        var resposta = await client.PostAsJsonAsync("/api/v1/pessoas", Pessoa("Tipo trocado", fixture.ContaGerencialReceitaId, null));

        resposta.StatusCode.Should().Be(HttpStatusCode.BadRequest, await resposta.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task CriarEAtualizar_ContasValidas_Gravam()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);

        var criar = await client.PostAsJsonAsync("/api/v1/pessoas", Pessoa("Válida", fixture.ContaGerencialDespesaId, fixture.ContaGerencialReceitaId));
        criar.StatusCode.Should().Be(HttpStatusCode.Created, await criar.Content.ReadAsStringAsync());
        var id = (await criar.Content.ReadFromJsonAsync<IdDto>())!.Id;

        var atualizarInvalida = await client.PutAsJsonAsync($"/api/v1/pessoas/{id}", Pessoa("Válida", fixture.ContaGerencialDespesaId, Guid.NewGuid()));
        atualizarInvalida.StatusCode.Should().Be(HttpStatusCode.BadRequest, await atualizarInvalida.Content.ReadAsStringAsync());
    }

    private static object Pessoa(string nome, Guid? despesa, Guid? receita) => new
    {
        nome,
        tipoPessoa = "Juridica",
        ehPagador = false,
        ehRecebedor = true,
        contaGerencialDespesaId = despesa,
        contaGerencialReceitaId = receita
    };

    private sealed record IdDto(Guid Id);
}
