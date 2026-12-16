using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using ControleFinanceiro.Api.Tests.Financeiro;
using ControleFinanceiro.Api.Tests.Infrastructure;
using FluentAssertions;

namespace ControleFinanceiro.Api.Tests.FinanceAI.Agente;

/// <summary>
/// Paridade tela/API × MCP nos cadastros: ativar/inativar existe para cartões, contas bancárias,
/// formas de pagamento e contas gerenciais, e dá o mesmo resultado que o MCP com ativo=false.
/// EhCartao da forma de pagamento é derivado do tipo no servidor.
/// </summary>
public sealed class ParidadeAtivacaoCadastrosTests(CustomWebApplicationFactory factory) : AgenteTestBase(factory)
{
    private static async Task<bool> AtivoAsync(HttpClient client, string rota)
    {
        var resposta = await client.GetAsync(rota);
        resposta.StatusCode.Should().Be(HttpStatusCode.OK, await resposta.Content.ReadAsStringAsync());
        return (await resposta.Content.ReadFromJsonAsync<JsonObject>())!["ativo"]!.GetValue<bool>();
    }

    public static TheoryData<string> Recursos => new() { "cartoes", "contas-bancarias", "formas-pagamento", "contas-gerenciais" };

    [Theory]
    [MemberData(nameof(Recursos))]
    public async Task InativarEAtivar_PelaApi(string recurso)
    {
        var (scope, f) = await PrepararAsync();
        await using (scope)
        {
            using var client = Factory.CreateClient();
            var id = recurso switch
            {
                "cartoes" => f.CartaoId,
                "contas-bancarias" => f.ContaBancariaId,
                "formas-pagamento" => f.FormaPagamentoManualId,
                _ => f.ContaGerencialDespesaId
            };
            var rota = $"/api/v1/{recurso}/{id}";

            var inativar = await client.PatchAsync($"{rota}/inativar", null);
            inativar.StatusCode.Should().Be(HttpStatusCode.OK, await inativar.Content.ReadAsStringAsync());
            (await AtivoAsync(client, rota)).Should().BeFalse();

            (await client.PatchAsync($"{rota}/ativar", null)).StatusCode.Should().Be(HttpStatusCode.OK);
            (await AtivoAsync(client, rota)).Should().BeTrue();

            (await client.PatchAsync($"/api/v1/{recurso}/{Guid.NewGuid()}/inativar", null)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        }
    }

    [Fact]
    public async Task InativarCartao_ApiEMcp_MesmoResultado()
    {
        var (scope, f) = await PrepararAsync();
        await using (scope)
        {
            using var client = Factory.CreateClient();
            var rota = $"/api/v1/cartoes/{f.CartaoId}";
            var antes = (await client.GetFromJsonAsync<JsonObject>(rota))!;
            (await client.PatchAsync($"{rota}/inativar", null)).EnsureSuccessStatusCode();
            var viaApi = (await client.GetFromJsonAsync<JsonObject>(rota))!;
            (await client.PatchAsync($"{rota}/ativar", null)).EnsureSuccessStatusCode();

            await ConfirmarOuSucessoAsync(scope.ServiceProvider, "gerenciar_cartao", new { acao = "atualizar", cartaoId = f.CartaoId, ativo = false });
            var viaMcp = (await client.GetFromJsonAsync<JsonObject>(rota))!;
            viaMcp.Remove("updatedAtUtc");
            viaApi.Remove("updatedAtUtc");

            viaMcp.ToJsonString().Should().Be(viaApi.ToJsonString());
            viaApi["ativo"]!.GetValue<bool>().Should().BeFalse();
            viaApi["nome"]!.GetValue<string>().Should().Be(antes["nome"]!.GetValue<string>());
        }
    }

    [Theory]
    [InlineData("credito", true)]
    [InlineData("pix", false)]
    public async Task FormaPagamento_EhCartaoDerivadoDoTipo_ApiEMcp(string tipo, bool esperado)
    {
        var (scope, _) = await PrepararAsync();
        await using (scope)
        {
            using var client = Factory.CreateClient();
            var tipoApi = tipo switch { "credito" => 6, "debito" => 5, _ => 2 };
            var criada = await client.PostAsJsonAsync("/api/v1/formas-pagamento", new
            {
                nome = $"API {tipo}", tipo = tipoApi, ehCartao = !esperado, baixarAutomaticamente = false, ativo = true
            });
            criada.StatusCode.Should().Be(HttpStatusCode.Created, await criada.Content.ReadAsStringAsync());
            (await criada.Content.ReadFromJsonAsync<JsonObject>())!["ehCartao"]!.GetValue<bool>().Should().Be(esperado);

            var mcp = await ConfirmarOuSucessoAsync(scope.ServiceProvider, "gerenciar_forma_pagamento", new { acao = "criar", nome = $"MCP {tipo}", tipo });
            var id = mcp["dados"]!["formaPagamentoId"]!.GetValue<Guid>();
            (await client.GetFromJsonAsync<JsonObject>($"/api/v1/formas-pagamento/{id}"))!["ehCartao"]!.GetValue<bool>().Should().Be(esperado);
        }
    }

    private async Task<JsonObject> ConfirmarOuSucessoAsync(IServiceProvider services, string ferramenta, object argumentos)
    {
        var resumo = await ChamarAsync(services, ferramenta, argumentos);
        Status(resumo).Should().Be("aguardando_confirmacao", resumo.ToJsonString());
        var comCodigo = System.Text.Json.JsonSerializer.SerializeToNode(argumentos)!.AsObject();
        comCodigo["confirmacao"] = resumo["confirmacao"]!.GetValue<string>();
        var saida = await ChamarAsync(services, ferramenta, comCodigo.ToJsonString());
        saida["sucesso"]!.GetValue<bool>().Should().BeTrue(saida.ToJsonString());
        return saida;
    }
}
