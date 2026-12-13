using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using ControleFinanceiro.Api.Tests.Infrastructure;
using FluentAssertions;

namespace ControleFinanceiro.Api.Tests.Financeiro;

/// <summary>Filtros, ordenação e busca das listagens (LOG-26, LOG-31).</summary>
public sealed class ListagensFiltrosEBuscaTests(CustomWebApplicationFactory factory) : IClassFixture<CustomWebApplicationFactory>
{
    [Fact]
    public async Task Movimentacoes_FiltroExplicitoPorCancelada_EncontraEstornadas()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        var hoje = DatasNegocio.Hoje;
        var conta = await CriarContaPagarAsync(client, fixture, hoje, 80m, "Conta estornada");
        (await client.PostAsJsonAsync($"/api/v1/contas-pagar/{conta}/liquidar", new
        {
            dataLiquidacao = hoje.ToString("yyyy-MM-dd"),
            contaBancariaId = fixture.ContaBancariaId,
            valorLiquidacao = 80m,
            atualizarValorConta = true
        })).EnsureSuccessStatusCode();
        (await client.PostAsJsonAsync($"/api/v1/contas-pagar/{conta}/estornar", new { })).EnsureSuccessStatusCode();

        var padrao = await GetJsonAsync(client, "/api/v1/movimentacoes?pageSize=50");
        Itens(padrao).Should().NotContain(m => m["statusCodigo"]!.GetValue<string>() == "CANCELADA");

        var canceladas = await GetJsonAsync(client, "/api/v1/movimentacoes?statusCodigo=CANCELADA&pageSize=50");
        Itens(canceladas).Should().NotBeEmpty()
            .And.OnlyContain(m => m["statusCodigo"]!.GetValue<string>() == "CANCELADA");
    }

    [Fact]
    public async Task Faturas_OrdenarPorQuantidadeItens_UsaContagemDeItens()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        // Fatura de abril: 2 itens e total menor; fatura de maio: 1 item e total maior.
        await CriarCompraCartaoAsync(client, fixture, "2026-04-05", "2026-04-20", 50m, "Compra A");
        await CriarCompraCartaoAsync(client, fixture, "2026-04-06", "2026-04-20", 60m, "Compra B");
        await CriarCompraCartaoAsync(client, fixture, "2026-05-05", "2026-05-20", 900m, "Compra C");

        var asc = await GetJsonAsync(client, "/api/v1/faturas?sortBy=quantidadeItens&sortDirection=Asc&pageSize=1");
        var desc = await GetJsonAsync(client, "/api/v1/faturas?sortBy=quantidadeItens&sortDirection=Desc&pageSize=1");

        asc["totalItems"]!.GetValue<int>().Should().Be(2);
        Itens(asc).Single()["quantidadeItens"]!.GetValue<int>().Should().Be(1);
        Itens(desc).Single()["quantidadeItens"]!.GetValue<int>().Should().Be(2);
    }

    [Fact]
    public async Task ContasPagarCursor_FiltroVencidaMinusculo_IncluiPendenteAtrasadaComStatusEfetivo()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        var hoje = DatasNegocio.Hoje;
        var atrasada = await CriarContaPagarAsync(client, fixture, hoje.AddDays(-3), 40m, "Atrasada sem job");
        await CriarContaPagarAsync(client, fixture, hoje.AddDays(10), 40m, "Futura");

        var cursor = await GetJsonAsync(client, "/api/v1/contas-pagar/cursor?statusCodigos=vencida&pageSize=50");

        var itens = Itens(cursor);
        itens.Should().ContainSingle();
        itens[0]["id"]!.GetValue<Guid>().Should().Be(atrasada);
        itens[0]["statusCodigo"]!.GetValue<string>().Should().Be("VENCIDA");
    }

    [Fact]
    public async Task Planos_BuscaIgnoraMaiusculas()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        (await client.PostAsJsonAsync("/api/v1/planos", new
        {
            nome = "Viagem Europa",
            valorMensal = 300m,
            numParcelas = 12,
            contaBancariaCaixaId = fixture.ContaBancariaId
        })).EnsureSuccessStatusCode();

        var lista = await GetJsonAsync(client, "/api/v1/planos?search=viagem");

        Itens(lista).Should().ContainSingle();
    }

    [Theory]
    [InlineData("/api/v1/formas-pagamento?tipo=99")]
    [InlineData("/api/v1/formas-pagamento?tipos=99")]
    [InlineData("/api/v1/contas-gerenciais?tipo=99")]
    [InlineData("/api/v1/pessoas?tipoPessoa=99")]
    public async Task Listagens_TipoForaDoEnum_Retornam400(string url)
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();

        var resposta = await client.GetAsync(url);

        resposta.StatusCode.Should().Be(HttpStatusCode.BadRequest, await resposta.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Busca_CuringasDoLike_SaoTratadosComoTextoLiteral()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        await CriarFormaPagamentoAsync(client, "Promo 50% off");
        await CriarFormaPagamentoAsync(client, "Promo 500 reais");
        await CriarFormaPagamentoAsync(client, "Vale a_b");
        await CriarFormaPagamentoAsync(client, "Vale axb");

        var porcentagem = await GetJsonAsync(client, "/api/v1/formas-pagamento?search=50%25&pageSize=50");
        var sublinhado = await GetJsonAsync(client, "/api/v1/formas-pagamento?search=a_b&pageSize=50");

        Itens(porcentagem).Select(f => f["nome"]!.GetValue<string>()).Should().Equal("Promo 50% off");
        Itens(sublinhado).Select(f => f["nome"]!.GetValue<string>()).Should().Equal("Vale a_b");
    }

    private static List<JsonNode> Itens(JsonNode pagina) => pagina["items"]!.AsArray().Select(i => i!).ToList();

    private static async Task<JsonNode> GetJsonAsync(HttpClient client, string url)
    {
        var resposta = await client.GetAsync(url);
        var corpo = await resposta.Content.ReadAsStringAsync();
        resposta.StatusCode.Should().Be(HttpStatusCode.OK, corpo);
        return JsonNode.Parse(corpo)!;
    }

    private static async Task CriarFormaPagamentoAsync(HttpClient client, string nome)
    {
        var resposta = await client.PostAsJsonAsync("/api/v1/formas-pagamento", new
        {
            nome,
            tipo = "Pix",
            ehCartao = false,
            baixarAutomaticamente = false,
            ativo = true
        });
        resposta.StatusCode.Should().Be(HttpStatusCode.Created, await resposta.Content.ReadAsStringAsync());
    }

    private static async Task<Guid> CriarContaPagarAsync(HttpClient client, FinancialFixtureSeed.FixtureIds fixture, DateOnly vencimento, decimal valor, string descricao)
    {
        var response = await client.PostAsJsonAsync("/api/v1/contas-pagar", new
        {
            dataEmissao = vencimento.AddDays(-5).ToString("yyyy-MM-dd"),
            pagadorId = fixture.PagadorId,
            recebedorId = fixture.RecebedorId,
            dataVencimento = vencimento.ToString("yyyy-MM-dd"),
            formaPagamentoId = fixture.FormaPagamentoManualId,
            valorOriginal = valor,
            valorDesconto = 0m,
            valorJuros = 0m,
            valorMulta = 0m,
            quantidadeParcelas = 1,
            descricao,
            rateios = new[] { new { contaGerencialId = fixture.ContaGerencialDespesaId, valor } }
        });
        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return JsonNode.Parse(await response.Content.ReadAsStringAsync())!["id"]!.GetValue<Guid>();
    }

    private static async Task CriarCompraCartaoAsync(
        HttpClient client, FinancialFixtureSeed.FixtureIds fixture, string dataEmissao, string vencimento, decimal valor, string descricao)
    {
        var response = await client.PostAsJsonAsync("/api/v1/contas-pagar", new
        {
            dataEmissao,
            pagadorId = fixture.PagadorId,
            recebedorId = fixture.RecebedorId,
            dataVencimento = vencimento,
            formaPagamentoId = fixture.FormaPagamentoCartaoId,
            cartaoId = fixture.CartaoId,
            valorOriginal = valor,
            valorDesconto = 0m,
            valorJuros = 0m,
            valorMulta = 0m,
            quantidadeParcelas = 1,
            descricao,
            rateios = new[] { new { contaGerencialId = fixture.ContaGerencialDespesaId, valor } }
        });
        response.EnsureSuccessStatusCode();
    }
}
