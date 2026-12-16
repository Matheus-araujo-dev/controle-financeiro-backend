using System.Net;
using System.Net.Http.Json;
using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Contracts.Conciliacao;
using FluentAssertions;

namespace ControleFinanceiro.Api.Tests.Financeiro;

public sealed class ConciliacaoBancariaCompatibilidadeTests(CustomWebApplicationFactory factory) : IClassFixture<CustomWebApplicationFactory>
{
    /// <summary>R2-BE-37: extrato acima do teto é recusado antes de sugerir vínculos.</summary>
    [Fact]
    public async Task Importar_ExtratoAcimaDoTetoDeLinhas_Retorna400()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        var linhas = Enumerable.Range(1, ControleFinanceiro.Application.Conciliacao.ConciliacaoAppService.MaximoLinhasExtrato + 1)
            .Select(i => $"01/09/2026;Compra {i};-{i},00;{i}");
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent(fixture.ContaBancariaId.ToString()), "contaBancariaId");
        form.Add(new StringContent("Data;Descricao;Valor;Documento\n" + string.Join('\n', linhas)), "arquivo", "grande.csv");

        var resposta = await client.PostAsync("/api/v1/conciliacoes", form);

        resposta.StatusCode.Should().Be(HttpStatusCode.BadRequest, await resposta.Content.ReadAsStringAsync());
        (await resposta.Content.ReadAsStringAsync()).Should().Contain("5000");
    }

    /// <summary>R2-BE-37: a sugestão indexada por valor continua casando valor igual e data próxima.</summary>
    [Fact]
    public async Task Importar_SugereAMovimentacaoDeMesmoValorEData()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        var conta = await client.CriarContaPagarAsync(ApiTestClient.NovaContaPagar(
            fixture, 87.35m, DatasNegocio.Hoje, DatasNegocio.Hoje, "Conta do extrato"));
        (await client.PostAsJsonAsync($"/api/v1/contas-pagar/{conta.Id}/liquidar", new
        {
            dataLiquidacao = DatasNegocio.Hoje,
            contaBancariaId = fixture.ContaBancariaId,
            valorLiquidacao = 87.35m,
            atualizarValorConta = false
        })).StatusCode.Should().Be(HttpStatusCode.OK);
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent(fixture.ContaBancariaId.ToString()), "contaBancariaId");
        form.Add(new StringContent($"Data;Descricao;Valor;Documento\n{DatasNegocio.Hoje:dd/MM/yyyy};Pagamento;-87,35;1\n{DatasNegocio.Hoje:dd/MM/yyyy};Outro;-12,00;2"), "arquivo", "extrato.csv");

        var resposta = await client.PostAsync("/api/v1/conciliacoes", form);

        resposta.StatusCode.Should().Be(HttpStatusCode.Created, await resposta.Content.ReadAsStringAsync());
        var detalhe = (await resposta.Content.ReadFromJsonAsync<ConciliacaoDetalheResponse>())!;
        detalhe.Itens.Single(i => i.Valor == -87.35m).SugestaoMovimentacaoId.Should().NotBeNull();
        detalhe.Itens.Single(i => i.Valor == -12m).SugestaoMovimentacaoId.Should().BeNull();
    }

    [Fact]
    public async Task ListarPaginado_DevePaginarBuscarETrazerNomeDaConta()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        for (var i = 1; i <= 3; i++)
        {
            using var form = new MultipartFormDataContent();
            form.Add(new StringContent(fixture.ContaBancariaId.ToString()), "contaBancariaId");
            form.Add(new StringContent($"Data;Descricao;Valor;Documento\n0{i}/09/2026;Mercado {i};-1{i},50;{i}"), "arquivo", i == 3 ? "outubro.csv" : $"setembro-{i}.csv");
            (await client.PostAsync("/api/v1/conciliacoes", form)).StatusCode.Should().Be(HttpStatusCode.Created);
        }

        var pagina = (await client.GetFromJsonAsync<ControleFinanceiro.Contracts.Common.PagedResult<ConciliacaoResumoResponse>>(
            "/api/v1/conciliacoes/paginado?page=1&pageSize=2"))!;
        pagina.TotalItems.Should().Be(3);
        pagina.Items.Should().HaveCount(2).And.OnlyContain(x => x.ContaBancariaNome == "Conta operacional");

        var busca = (await client.GetFromJsonAsync<ControleFinanceiro.Contracts.Common.PagedResult<ConciliacaoResumoResponse>>(
            "/api/v1/conciliacoes/paginado?busca=SETEMBRO"))!;
        busca.TotalItems.Should().Be(2);

        var legado = (await client.GetFromJsonAsync<ConciliacaoResumoResponse[]>("/api/v1/conciliacoes"))!;
        legado.Should().HaveCount(3).And.OnlyContain(x => x.ContaBancariaNome == "Conta operacional");
    }

    [Theory]
    [InlineData("extrato.csv", "Data;Descricao;Valor;Documento\n01/09/2026;Mercado;-10,50;123\n02/09/2026;Credito;20,00;")]
    [InlineData("extrato.ofx", "<OFX><BANKTRANLIST><STMTTRN><DTPOSTED>20260901</DTPOSTED><TRNAMT>-10.50</TRNAMT><MEMO>Mercado</MEMO><CHECKNUM>123</CHECKNUM></STMTTRN><STMTTRN><DTPOSTED>20260902</DTPOSTED><TRNAMT>20.00</TRNAMT><MEMO>Credito</MEMO></STMTTRN></BANKTRANLIST></OFX>")]
    public async Task FluxoBancario_PreservaImportacaoListaEDecisoes(string nome, string texto)
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent(fixture.ContaBancariaId.ToString()), "contaBancariaId");
        form.Add(new StringContent(texto), "arquivo", nome);
        var result = await client.PostAsync("/api/v1/conciliacoes", form);
        result.StatusCode.Should().Be(HttpStatusCode.Created, await result.Content.ReadAsStringAsync());
        var session = (await result.Content.ReadFromJsonAsync<ConciliacaoDetalheResponse>())!;
        session.Itens.OrderBy(x => x.Data).Select(x => x.Valor).Should().Equal(-10.50m, 20m);
        var lista = (await client.GetFromJsonAsync<ConciliacaoResumoResponse[]>("/api/v1/conciliacoes"))!;
        lista.Should().ContainSingle(x => x.Id == session.Id && x.ContaBancariaId == fixture.ContaBancariaId);
        var itens = session.Itens.OrderBy(x => x.Data).ToArray();
        // CC-10: o CSV exercita as rotas POST novas; o OFX, os PATCH mantidos por compatibilidade.
        var viaPost = nome.EndsWith(".csv", StringComparison.Ordinal);
        var conciliarUrl = $"/api/v1/conciliacoes/{session.Id}/itens/{itens[0].Id}/conciliar";
        var ignorarUrl = $"/api/v1/conciliacoes/{session.Id}/itens/{itens[1].Id}/ignorar";
        // Como a tela: conciliar sem movimentação é recusado (o item segue pendente).
        (viaPost
                ? await client.PostAsJsonAsync(conciliarUrl, new { movimentacaoId = (Guid?)null })
                : await client.PatchAsJsonAsync(conciliarUrl, new { movimentacaoId = (Guid?)null }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (viaPost ? await client.PostAsync(ignorarUrl, null) : await client.PatchAsync(ignorarUrl, null))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);
        var ignorarPrimeiro = $"/api/v1/conciliacoes/{session.Id}/itens/{itens[0].Id}/ignorar";
        (viaPost ? await client.PostAsync(ignorarPrimeiro, null) : await client.PatchAsync(ignorarPrimeiro, null))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);
        var final = (await client.GetFromJsonAsync<ConciliacaoDetalheResponse>($"/api/v1/conciliacoes/{session.Id}"))!;
        final.Status.Should().Be("Concluida");
        final.Itens.Should().OnlyContain(x => x.Status == "Ignorado");
        (await client.GetAsync($"/api/v1/faturas/{Guid.NewGuid()}/conciliacoes/{session.Id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }
}
