using System.Net;
using System.Net.Http.Json;
using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Contracts.Financeiro.Common;
using ControleFinanceiro.Contracts.Financeiro.ContasPagar;
using ControleFinanceiro.Contracts.Financeiro.ContasReceber;
using FluentAssertions;

namespace ControleFinanceiro.Api.Tests.Financeiro;

/// <summary>Liquidação em lote: uma transação por conta, resultado por conta, teto de 100.</summary>
public sealed class LiquidacaoEmLoteTests(CustomWebApplicationFactory factory) : IClassFixture<CustomWebApplicationFactory>
{
    private static DateOnly Hoje => DatasNegocio.Hoje;

    [Fact]
    public async Task ContasPagar_LiquidaAsValidas_EInformaAFalhaSemDesfazerAsOutras()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var f = await FinancialFixtureSeed.CreateAsync(client);
        var a = await client.CriarContaPagarAsync(ApiTestClient.NovaContaPagar(f, 100m, Hoje, Hoje, "Conta A"));
        var b = await client.CriarContaPagarAsync(ApiTestClient.NovaContaPagar(f, 40.5m, Hoje, Hoje, "Conta B"));
        var jaPaga = await client.CriarContaPagarAsync(ApiTestClient.NovaContaPagar(f, 10m, Hoje, Hoje, "Já paga"));
        (await client.PostAsJsonAsync($"/api/v1/contas-pagar/{jaPaga.Id}/liquidar",
            new LiquidarContaPagarRequest(10m, Hoje, f.ContaBancariaId))).StatusCode.Should().Be(HttpStatusCode.OK);
        var inexistente = Guid.NewGuid();

        var resposta = await client.PostAsJsonAsync("/api/v1/contas-pagar/liquidar-lote",
            new LiquidarContasLoteRequest([a.Id, jaPaga.Id, inexistente, b.Id, a.Id], Hoje, f.ContaBancariaId));

        resposta.StatusCode.Should().Be(HttpStatusCode.OK, await resposta.Content.ReadAsStringAsync());
        var lote = (await resposta.Content.ReadFromJsonAsync<LiquidacaoLoteResponse>())!;
        lote.Total.Should().Be(4, "o id repetido conta uma vez");
        lote.Liquidadas.Should().Be(2);
        lote.Falhas.Should().Be(2);
        lote.Itens.Single(i => i.Id == a.Id).Should().BeEquivalentTo(new LiquidacaoLoteItemResponse(a.Id, true, "LIQUIDADA", 100m, null));
        lote.Itens.Single(i => i.Id == b.Id).ValorLiquidado.Should().Be(40.5m);
        lote.Itens.Single(i => i.Id == jaPaga.Id).Sucesso.Should().BeFalse();
        lote.Itens.Single(i => i.Id == jaPaga.Id).Erro.Should().NotBeNullOrWhiteSpace();
        lote.Itens.Single(i => i.Id == inexistente).Erro.Should().Be("Conta não encontrada.");

        (await client.ObterAsync<ContaPagarDetalheResponse>($"/api/v1/contas-pagar/{a.Id}"))!.StatusCodigo.Should().Be("LIQUIDADA");
        (await client.ObterAsync<ContaPagarDetalheResponse>($"/api/v1/contas-pagar/{b.Id}"))!.StatusCodigo.Should().Be("LIQUIDADA");
    }

    [Fact]
    public async Task ContasReceber_LiquidaPeloSaldoEmAberto()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var f = await FinancialFixtureSeed.CreateAsync(client);
        var criada = await client.PostAsJsonAsync("/api/v1/contas-receber", new
        {
            dataEmissao = Hoje,
            pagadorId = f.PagadorId,
            dataVencimento = Hoje,
            formaPagamentoId = f.FormaPagamentoManualId,
            valorOriginal = 300m,
            quantidadeParcelas = 1,
            descricao = "Aluguel recebido",
            rateios = new[] { new { contaGerencialId = f.ContaGerencialReceitaId, valor = 300m } }
        });
        criada.StatusCode.Should().Be(HttpStatusCode.Created, await criada.Content.ReadAsStringAsync());
        var conta = await criada.LerAsync<ContaReceberDetalheResponse>();

        var resposta = await client.PostAsJsonAsync("/api/v1/contas-receber/liquidar-lote",
            new LiquidarContasLoteRequest([conta.Id], Hoje, f.ContaBancariaId));

        resposta.StatusCode.Should().Be(HttpStatusCode.OK, await resposta.Content.ReadAsStringAsync());
        var lote = (await resposta.Content.ReadFromJsonAsync<LiquidacaoLoteResponse>())!;
        lote.Itens.Should().ContainSingle().Which.Should().BeEquivalentTo(new LiquidacaoLoteItemResponse(conta.Id, true, "LIQUIDADA", 300m, null));
    }

    [Fact]
    public async Task Lote_VazioAcimaDoTetoOuSemContaBancaria_Retorna400()
    {
        using var client = factory.CreateClient();
        var conta = Guid.NewGuid();

        var vazio = await client.PostAsJsonAsync("/api/v1/contas-pagar/liquidar-lote", new LiquidarContasLoteRequest([], Hoje, conta));
        var acima = await client.PostAsJsonAsync("/api/v1/contas-receber/liquidar-lote",
            new LiquidarContasLoteRequest(Enumerable.Range(0, 101).Select(_ => Guid.NewGuid()).ToArray(), Hoje, conta));
        var semConta = await client.PostAsJsonAsync("/api/v1/contas-pagar/liquidar-lote", new LiquidarContasLoteRequest([Guid.NewGuid()], Hoje, Guid.Empty));

        vazio.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        acima.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        semConta.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Listagem_ExpoeCartaoEContaDaFatura()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var f = await FinancialFixtureSeed.CreateAsync(client);
        var compra = await client.CriarCompraCartaoAsync(f, Hoje, 80m, "Compra no cartão");
        var comum = await client.CriarContaPagarAsync(ApiTestClient.NovaContaPagar(f, 20m, Hoje, Hoje, "Boleto"));

        var lista = (await client.ObterAsync<ContaPagarListResponse>(
            "/api/v1/contas-pagar?pageSize=50&statusCodigos=EM_FATURA&statusCodigos=PENDENTE&statusCodigos=VENCIDA"))!;

        var itemCompra = lista.Items.Single(i => i.Id == compra.Id);
        itemCompra.CartaoId.Should().Be(f.CartaoId);
        itemCompra.EhContaDaFatura.Should().BeFalse();
        var itemComum = lista.Items.Single(i => i.Id == comum.Id);
        itemComum.CartaoId.Should().BeNull();
        itemComum.EhContaDaFatura.Should().BeFalse();
        itemComum.PlanoId.Should().BeNull();
    }
}
