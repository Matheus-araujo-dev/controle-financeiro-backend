using System.Net;
using System.Net.Http.Json;
using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Contracts.Financeiro.Common;
using ControleFinanceiro.Contracts.Financeiro.ContasPagar;
using FluentAssertions;

namespace ControleFinanceiro.Api.Tests.Financeiro;

public sealed class FaturasBloqueioEPaginacaoTests(CustomWebApplicationFactory factory)
    : IClassFixture<CustomWebApplicationFactory>
{
    private readonly CustomWebApplicationFactory _factory = factory;

    [Fact]
    public async Task ListarItens_DeveRetornarItensPaginados()
    {
        await _factory.ResetDatabaseAsync();
        using var client = _factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);

        await CriarCompraCartaoAsync(client, fixture, "2026-04-05", 100m, "Compra A");
        await CriarCompraCartaoAsync(client, fixture, "2026-04-07", 50m, "Compra B");

        var faturas = await client.GetFromJsonAsync<FaturaListResponse>("/api/v1/faturas");
        var fatura = faturas!.Items.Single(x => x.Competencia == "2026-04");

        var resp = await client.GetFromJsonAsync<FaturaItensResponse>($"/api/v1/faturas/{fatura.Id}/itens?pageSize=10");

        resp.Should().NotBeNull();
        resp!.TotalItems.Should().Be(2);
        resp.Items.Should().HaveCount(2);
        resp.Page.Should().Be(1);
    }

    [Fact]
    public async Task ListarItens_ComCompraCancelada_SomaDosItensDeveBaterComOTotalDaFatura()
    {
        // PRD-01: o cancelado aparece como o par compra + estorno, e a soma dos itens é o total da fatura.
        await _factory.ResetDatabaseAsync();
        using var client = _factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);

        await CriarCompraCartaoAsync(client, fixture, "2026-04-05", 100m, "Compra A");
        var canceladaId = await CriarCompraCartaoAsync(client, fixture, "2026-04-07", 50m, "Compra B");
        (await client.PostAsJsonAsync($"/api/v1/contas-pagar/{canceladaId}/cancelar", new { })).EnsureSuccessStatusCode();

        var faturas = await client.GetFromJsonAsync<FaturaListResponse>("/api/v1/faturas");
        var fatura = faturas!.Items.Single(x => x.Competencia == "2026-04");
        var resp = await client.GetFromJsonAsync<FaturaItensComEstornoResponse>($"/api/v1/faturas/{fatura.Id}/itens?pageSize=10");

        resp!.Items.Sum(i => i.ValorLiquido).Should().Be(fatura.ValorTotal);
        fatura.ValorTotal.Should().Be(100m);
        resp.Items.Where(i => i.ContaPagarId == canceladaId).Select(i => (i.ValorLiquido, i.EhEstorno))
            .Should().BeEquivalentTo(new[] { (50m, false), (-50m, true) });
    }

    [Fact]
    public async Task ListarItens_InformaReembolsoGeradoPorItem()
    {
        await _factory.ResetDatabaseAsync();
        using var client = _factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);

        var comReembolso = await CriarCompraCartaoAsync(client, fixture, "2026-04-05", 100m, "Compra reembolsada");
        var semReembolso = await CriarCompraCartaoAsync(client, fixture, "2026-04-07", 50m, "Compra normal");

        var criar = await client.PostAsJsonAsync("/api/v1/reembolsos/contas-pagar", new
        {
            contaOrigemId = comReembolso, parcelarIgual = false, valorTotal = 100m,
            pagadoresIds = new[] { fixture.PagadorId }, formaPagamentoId = fixture.FormaPagamentoManualId,
            dataVencimento = "2026-05-10",
            descricao = "Reembolso compra",
            rateios = new[] { new { contaGerencialId = fixture.ContaGerencialReceitaId, valor = 100m } }
        });
        criar.StatusCode.Should().Be(HttpStatusCode.Created, await criar.Content.ReadAsStringAsync());

        var faturas = await client.GetFromJsonAsync<FaturaListResponse>("/api/v1/faturas");
        var fatura = faturas!.Items.Single(x => x.Competencia == "2026-04");
        var resp = await client.GetFromJsonAsync<FaturaItensComReembolsoResponse>($"/api/v1/faturas/{fatura.Id}/itens?pageSize=10");

        var item = resp!.Items.Single(i => i.ContaPagarId == comReembolso);
        item.GerouReembolso.Should().BeTrue();
        item.ReembolsoContaReceberIds.Should().ContainSingle();
        item.ReembolsoContaReceberId.Should().Be(item.ReembolsoContaReceberIds[0]);
        var normal = resp.Items.Single(i => i.ContaPagarId == semReembolso);
        normal.GerouReembolso.Should().BeFalse();
        normal.ReembolsoContaReceberIds.Should().BeEmpty();
        normal.ReembolsoContaReceberId.Should().BeNull();
    }

    private sealed record FaturaItemComReembolsoResponse(
        Guid ContaPagarId, bool GerouReembolso, IReadOnlyList<Guid> ReembolsoContaReceberIds, Guid? ReembolsoContaReceberId);

    private sealed record FaturaItensComReembolsoResponse(IReadOnlyCollection<FaturaItemComReembolsoResponse> Items);

    private sealed record FaturaItemComEstornoResponse(Guid ContaPagarId, decimal ValorLiquido, bool EhEstorno);

    private sealed record FaturaItensComEstornoResponse(IReadOnlyCollection<FaturaItemComEstornoResponse> Items);

    [Fact]
    public async Task ListarItens_FaturaInexistente_DeveRetornar404()
    {
        await _factory.ResetDatabaseAsync();
        using var client = _factory.CreateClient();

        var resp = await client.GetAsync($"/api/v1/faturas/{Guid.NewGuid()}/itens");

        resp.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task ListarItens_DeveAplicarPaginacao()
    {
        await _factory.ResetDatabaseAsync();
        using var client = _factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);

        for (var i = 1; i <= 5; i++)
        {
            await CriarCompraCartaoAsync(client, fixture, "2026-04-05", 10m * i, $"Compra {i:D2}");
        }

        var faturas = await client.GetFromJsonAsync<FaturaListResponse>("/api/v1/faturas");
        var fatura = faturas!.Items.Single(x => x.Competencia == "2026-04");

        var pagina1 = await client.GetFromJsonAsync<FaturaItensResponse>($"/api/v1/faturas/{fatura.Id}/itens?page=1&pageSize=3");
        var pagina2 = await client.GetFromJsonAsync<FaturaItensResponse>($"/api/v1/faturas/{fatura.Id}/itens?page=2&pageSize=3");

        pagina1.Should().NotBeNull();
        pagina1!.TotalItems.Should().Be(5);
        pagina1.TotalPages.Should().Be(2);
        pagina1.Items.Should().HaveCount(3);

        pagina2.Should().NotBeNull();
        pagina2!.Items.Should().HaveCount(2);
    }

    [Fact]
    public async Task AtualizarContaPagar_QuandoFaturaFechada_DeveRetornar400()
    {
        await _factory.ResetDatabaseAsync();
        using var client = _factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);

        var contaId = await CriarCompraCartaoAsync(client, fixture, "2026-04-05", 100m, "Compra fatura fechada");

        var faturas = await client.GetFromJsonAsync<FaturaListResponse>("/api/v1/faturas");
        var fatura = faturas!.Items.Single(x => x.Competencia == "2026-04");

        // Pagar a fatura (status = Paga)
        var pagar = await client.PostAsJsonAsync($"/api/v1/faturas/{fatura.Id}/pagar", new
        {
            dataPagamento = "2026-04-20",
            contaBancariaPagamentoId = fixture.ContaBancariaId,
            observacao = (string?)null
        });
        pagar.StatusCode.Should().Be(HttpStatusCode.OK);

        var original = await client.ObterAsync<ContaPagarDetalheResponse>($"/api/v1/contas-pagar/{contaId}");
        var edicao = new AtualizarContaPagarRequest(
            original.Id, original.NumeroDocumento, original.DataEmissao, original.PagadorId, original.RecebedorId,
            original.DataVencimento, original.FormaPagamentoId, original.CartaoId, original.ContaBancariaId,
            DataLiquidacao: null, ValorOriginal: 250m, original.ValorDesconto, original.ValorJuros, original.ValorMulta,
            original.QuantidadeParcelas, "Editada com fatura paga", original.Observacao,
            [new RateioRequest(fixture.ContaGerencialDespesaId, 250m)], Recorrencia: null);

        // Fatura paga: a edição do item é recusada.
        var editarComFaturaPaga = await client.PutAsJsonAsync($"/api/v1/contas-pagar/{contaId}", edicao, ApiTestClient.Json);
        editarComFaturaPaga.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // Estornar o pagamento: como a data de fechamento já passou, a fatura volta para Fechada (ARQ-12).
        var estornarFatura = await client.PostAsync($"/api/v1/faturas/{fatura.Id}/estornar", null);
        estornarFatura.StatusCode.Should().Be(HttpStatusCode.OK);
        var faturaFechada = await client.GetFromJsonAsync<FaturaDetalheResponse>($"/api/v1/faturas/{fatura.Id}");
        faturaFechada!.StatusCodigo.Should().Be("FECHADA");

        // Fatura fechada: a edição também é recusada e nada muda na conta.
        var editarComFaturaFechada = await client.PutAsJsonAsync($"/api/v1/contas-pagar/{contaId}", edicao, ApiTestClient.Json);
        editarComFaturaFechada.StatusCode.Should().Be(HttpStatusCode.BadRequest, await editarComFaturaFechada.Content.ReadAsStringAsync());
        (await editarComFaturaFechada.Content.ReadAsStringAsync()).Should().Contain("faturas fechadas");

        var depois = await client.ObterAsync<ContaPagarDetalheResponse>($"/api/v1/contas-pagar/{contaId}");
        depois.ValorOriginal.Should().Be(100m);
        depois.Descricao.Should().Be("Compra fatura fechada");
    }

    [Fact]
    public async Task CancelarContaPagar_QuandoFaturaFechada_DeveLancarErroSeVinculada()
    {
        await _factory.ResetDatabaseAsync();
        using var client = _factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);

        // Importar o item pelo fluxo único (envio do arquivo + criação na revisão) para que FaturaCartaoId seja setado
        var revisao = await ImportacaoFaturaTestes.AbrirRevisaoAsync(_factory, client,
            System.Text.Encoding.UTF8.GetBytes("data,descricao,valor\n2026-04-05,Item importado bloqueio,\"80,00\""), "fatura.csv");
        var criar = await client.PostAsJsonAsync(
            $"/api/v1/faturas/{revisao.FaturaId}/conciliacoes/{revisao.Id}/itens/{revisao.Itens.Single().Id}/criar",
            new
            {
                descricao = "Item importado bloqueio",
                recebedorId = fixture.RecebedorId,
                pagadorId = fixture.PagadorId,
                formaPagamentoId = fixture.FormaPagamentoCartaoId,
                rateios = new[] { new { contaGerencialId = fixture.ContaGerencialDespesaId, valor = 80m } }
            });
        criar.StatusCode.Should().Be(HttpStatusCode.NoContent, await criar.Content.ReadAsStringAsync());

        var faturas = await client.GetFromJsonAsync<FaturaListResponse>("/api/v1/faturas");
        var fatura = faturas!.Items.Single(x => x.Competencia == "2026-04");

        // Fechar a fatura
        var fechar = await client.PostAsync($"/api/v1/faturas/{fatura.Id}/fechar", null);
        fechar.StatusCode.Should().Be(HttpStatusCode.OK);

        var detalhe = await client.GetFromJsonAsync<FaturaDetalheResponse>($"/api/v1/faturas/{fatura.Id}");
        var contaId = detalhe!.Itens.First().ContaPagarId;

        // Cancelar item de fatura fechada (FaturaCartaoId setado) deve retornar 400
        var cancelar = await client.PostAsJsonAsync($"/api/v1/contas-pagar/{contaId}/cancelar", new { });
        cancelar.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    private static async Task<Guid> CriarCompraCartaoAsync(
        HttpClient client,
        FinancialFixtureSeed.FixtureIds fixture,
        string dataEmissao,
        decimal valor,
        string descricao)
    {
        return await client.CriarCompraCartaoAsync(
            fixture, DateOnly.Parse(dataEmissao), new DateOnly(2026, 4, 20), valor, descricao, pagadorId: fixture.PagadorId);
    }

    private sealed record FaturaListResponse(
        IReadOnlyCollection<FaturaResumoResponse> Items,
        int Page,
        int PageSize,
        int TotalItems,
        int TotalPages,
        object Summary);

    private sealed record FaturaResumoResponse(
        Guid Id,
        Guid CartaoId,
        string CartaoNome,
        string Competencia,
        DateOnly DataFechamento,
        DateOnly DataVencimento,
        decimal ValorTotal,
        DateOnly? DataPagamento,
        string StatusCodigo,
        string StatusNome,
        int QuantidadeItens);

    private sealed record FaturaDetalheResponse(
        Guid Id,
        Guid CartaoId,
        string Competencia,
        string StatusCodigo,
        DateOnly? DataPagamento,
        IReadOnlyCollection<FaturaItemResponse> Itens);

    private sealed record FaturaItemResponse(
        Guid ContaPagarId,
        string Descricao,
        string RecebedorNome,
        DateOnly DataCompra,
        decimal ValorLiquido,
        string StatusCodigo,
        int NumeroParcela,
        int QuantidadeParcelas);

    private sealed record FaturaItensResponse(
        IReadOnlyCollection<FaturaItemResponse> Items,
        int Page,
        int PageSize,
        int TotalItems,
        int TotalPages);

    private sealed record ConfirmarImportacaoFaturaResponse(int ContasCriadas, int ContasDuplicadas);
}
