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

    [Fact]
    public async Task Listar_RetornaChavePixPadraoENomesDasContasGerenciais()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);

        var comContas = await client.PostAsJsonAsync("/api/v1/pessoas", new
        {
            nome = "Lista Com Contas",
            tipoPessoa = "Juridica",
            ehPagador = true,
            ehRecebedor = true,
            contaGerencialDespesaId = fixture.ContaGerencialDespesaId,
            contaGerencialReceitaId = fixture.ContaGerencialReceitaId,
            chavesPix = new[]
            {
                new { tipo = "Email", chave = "outra@example.com", padrao = false },
                new { tipo = "Email", chave = "padrao@example.com", padrao = true }
            }
        });
        comContas.StatusCode.Should().Be(HttpStatusCode.Created, await comContas.Content.ReadAsStringAsync());

        var unica = await client.PostAsJsonAsync("/api/v1/pessoas", new
        {
            nome = "Lista Chave Unica",
            tipoPessoa = "Fisica",
            chavesPix = new[] { new { tipo = "Email", chave = "unica@example.com", padrao = false } }
        });
        unica.StatusCode.Should().Be(HttpStatusCode.Created, await unica.Content.ReadAsStringAsync());

        var semNada = await client.PostAsJsonAsync("/api/v1/pessoas", new { nome = "Lista Sem Nada", tipoPessoa = "Fisica" });
        semNada.StatusCode.Should().Be(HttpStatusCode.Created, await semNada.Content.ReadAsStringAsync());

        var lista = await client.GetFromJsonAsync<ListaDto>("/api/v1/pessoas?search=lista&pageSize=50");

        var itemContas = lista!.Items.Single(x => x.Nome == "Lista Com Contas");
        itemContas.ChavePixPadrao!.Chave.Should().Be("padrao@example.com");
        itemContas.ContaGerencialDespesaNome.Should().NotBeNullOrWhiteSpace();
        itemContas.ContaGerencialReceitaNome.Should().NotBeNullOrWhiteSpace();
        lista.Items.Single(x => x.Nome == "Lista Chave Unica").ChavePixPadrao!.Chave.Should().Be("unica@example.com");
        var itemSem = lista.Items.Single(x => x.Nome == "Lista Sem Nada");
        itemSem.ChavePixPadrao.Should().BeNull();
        itemSem.ContaGerencialDespesaNome.Should().BeNull();

        var vazia = await client.GetFromJsonAsync<ListaDto>("/api/v1/pessoas?search=inexistente-xyz");
        vazia!.Items.Should().BeEmpty();
    }

    private sealed record ChaveDto(string Tipo, string Chave, bool Padrao);

    private sealed record ItemDto(string Nome, ChaveDto? ChavePixPadrao, string? ContaGerencialDespesaNome, string? ContaGerencialReceitaNome);

    private sealed record ListaDto(IReadOnlyCollection<ItemDto> Items);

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
