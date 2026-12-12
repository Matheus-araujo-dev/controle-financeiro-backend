using System.Net;
using System.Net.Http.Json;
using ControleFinanceiro.Api.Tests.Infrastructure;
using FluentAssertions;

namespace ControleFinanceiro.Api.Tests.Financeiro;

/// <summary>
/// Liquidação dividida em mais de um meio de pagamento (<c>meiosPagamento</c>): uma movimentação
/// realizada por meio, cada uma na sua conta bancária.
/// </summary>
public sealed class LiquidacaoMeiosPagamentoTests(CustomWebApplicationFactory factory)
    : IClassFixture<CustomWebApplicationFactory>
{
    [Theory]
    [InlineData("contas-pagar", "Saida")]
    [InlineData("contas-receber", "Entrada")]
    public async Task Liquidar_ComDoisMeios_GeraUmaMovimentacaoPorMeio(string recurso, string tipo)
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        var segundaContaBancariaId = await CriarContaBancariaAsync(client);
        var id = await CriarContaAsync(client, fixture, recurso, 150m);

        var liquidar = await client.PostAsJsonAsync($"/api/v1/{recurso}/{id}/liquidar", new
        {
            dataLiquidacao = "2026-04-08",
            contaBancariaId = fixture.ContaBancariaId,
            valorLiquidacao = 150m,
            meiosPagamento = new object[]
            {
                new { contaBancariaId = fixture.ContaBancariaId, formaPagamentoId = fixture.FormaPagamentoManualId, valor = 100.10m },
                new { contaBancariaId = segundaContaBancariaId, valor = 49.90m }
            }
        });

        liquidar.StatusCode.Should().Be(HttpStatusCode.OK);
        var detalhe = await liquidar.Content.ReadFromJsonAsync<ContaDetalhe>();
        detalhe!.StatusCodigo.Should().Be("LIQUIDADA");

        var movimentos = await ListarRealizadasAsync(client, recurso, id);
        movimentos.Should().HaveCount(2);
        movimentos.Should().OnlyContain(x => x.Tipo == tipo && x.StatusCodigo == "EFETIVADA");
        movimentos.Single(x => x.ContaBancariaId == fixture.ContaBancariaId).Valor.Should().Be(100.10m);
        movimentos.Single(x => x.ContaBancariaId == segundaContaBancariaId).Valor.Should().Be(49.90m);

        // O estorno cancela todas as partes: nenhuma movimentação ativa sobra em nenhuma das contas.
        var estornar = await client.PostAsync($"/api/v1/{recurso}/{id}/estornar", null);
        estornar.StatusCode.Should().Be(HttpStatusCode.OK);
        (await estornar.Content.ReadFromJsonAsync<ContaDetalhe>())!.StatusCodigo.Should().Be("PENDENTE");
        (await ListarRealizadasAsync(client, recurso, id)).Should().NotContain(x => x.StatusCodigo != "CANCELADA");
    }

    [Theory]
    [InlineData("contas-pagar")]
    [InlineData("contas-receber")]
    public async Task Liquidar_ParcialComDoisMeios_MantemStatusParcial(string recurso)
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        var segundaContaBancariaId = await CriarContaBancariaAsync(client);
        var id = await CriarContaAsync(client, fixture, recurso, 150m);

        var liquidar = await client.PostAsJsonAsync($"/api/v1/{recurso}/{id}/liquidar", new
        {
            dataLiquidacao = "2026-04-08",
            contaBancariaId = fixture.ContaBancariaId,
            valorLiquidacao = 60m,
            meiosPagamento = new[]
            {
                new { contaBancariaId = fixture.ContaBancariaId, valor = 40m },
                new { contaBancariaId = segundaContaBancariaId, valor = 20m }
            }
        });

        liquidar.StatusCode.Should().Be(HttpStatusCode.OK);
        var detalhe = await liquidar.Content.ReadFromJsonAsync<ContaDetalhe>();
        detalhe!.StatusCodigo.Should().Be("PARCIAL");
        detalhe.ValorPago.Should().Be(60m);
        (await ListarRealizadasAsync(client, recurso, id)).Select(x => x.Valor).Should().BeEquivalentTo([40m, 20m]);
    }

    [Theory]
    [InlineData("contas-pagar")]
    [InlineData("contas-receber")]
    public async Task Liquidar_SomaDosMeiosDiferenteDoValor_Retorna400ENaoMovimenta(string recurso)
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        var segundaContaBancariaId = await CriarContaBancariaAsync(client);
        var id = await CriarContaAsync(client, fixture, recurso, 150m);

        var liquidar = await client.PostAsJsonAsync($"/api/v1/{recurso}/{id}/liquidar", new
        {
            dataLiquidacao = "2026-04-08",
            contaBancariaId = fixture.ContaBancariaId,
            valorLiquidacao = 150m,
            meiosPagamento = new[]
            {
                new { contaBancariaId = fixture.ContaBancariaId, valor = 100m },
                new { contaBancariaId = segundaContaBancariaId, valor = 49.99m }
            }
        });

        liquidar.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await liquidar.Content.ReadAsStringAsync()).Should().Contain("MeiosPagamento");
        (await ListarRealizadasAsync(client, recurso, id)).Should().BeEmpty();
    }

    [Theory]
    [InlineData("contas-pagar")]
    [InlineData("contas-receber")]
    public async Task Liquidar_MeioComContaBancariaInexistente_Retorna400(string recurso)
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        var id = await CriarContaAsync(client, fixture, recurso, 150m);

        var liquidar = await client.PostAsJsonAsync($"/api/v1/{recurso}/{id}/liquidar", new
        {
            dataLiquidacao = "2026-04-08",
            contaBancariaId = fixture.ContaBancariaId,
            valorLiquidacao = 150m,
            meiosPagamento = new[]
            {
                new { contaBancariaId = fixture.ContaBancariaId, valor = 100m },
                new { contaBancariaId = Guid.NewGuid(), valor = 50m }
            }
        });

        liquidar.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ListarRealizadasAsync(client, recurso, id)).Should().BeEmpty();
    }

    [Theory]
    [InlineData("contas-pagar")]
    [InlineData("contas-receber")]
    public async Task Liquidar_SemMeiosOuListaVazia_MantemUmaMovimentacaoNaContaInformada(string recurso)
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        var id = await CriarContaAsync(client, fixture, recurso, 150m);

        var liquidar = await client.PostAsJsonAsync($"/api/v1/{recurso}/{id}/liquidar", new
        {
            dataLiquidacao = "2026-04-08",
            contaBancariaId = fixture.ContaBancariaId,
            valorLiquidacao = 150m,
            meiosPagamento = Array.Empty<object>()
        });

        liquidar.StatusCode.Should().Be(HttpStatusCode.OK);
        var movimento = (await ListarRealizadasAsync(client, recurso, id)).Should().ContainSingle().Subject;
        movimento.ContaBancariaId.Should().Be(fixture.ContaBancariaId);
        movimento.Valor.Should().Be(150m);
    }

    private static async Task<Guid> CriarContaAsync(
        HttpClient client, FinancialFixtureSeed.FixtureIds fixture, string recurso, decimal valor)
    {
        var pagar = recurso == "contas-pagar";
        var response = await client.PostAsJsonAsync($"/api/v1/{recurso}", new
        {
            dataEmissao = "2026-04-04",
            recebedorId = pagar ? fixture.RecebedorId : (Guid?)null,
            pagadorId = pagar ? (Guid?)null : fixture.PagadorId,
            dataVencimento = "2026-04-25",
            formaPagamentoId = fixture.FormaPagamentoManualId,
            valorOriginal = valor,
            valorDesconto = 0m,
            valorJuros = 0m,
            valorMulta = 0m,
            quantidadeParcelas = 1,
            descricao = "Conta dividida",
            rateios = new[]
            {
                new { contaGerencialId = pagar ? fixture.ContaGerencialDespesaId : fixture.ContaGerencialReceitaId, valor }
            }
        });
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        return (await response.Content.ReadFromJsonAsync<IdResponse>())!.Id;
    }

    private static async Task<Guid> CriarContaBancariaAsync(HttpClient client)
    {
        var response = await client.PostAsJsonAsync("/api/v1/contas-bancarias", new
        {
            nome = "Conta secundaria",
            banco = "Banco Exemplo",
            agencia = "0001",
            numeroConta = "12345-7",
            tipoConta = "Corrente",
            saldoInicial = 1000m,
            dataSaldoInicial = "2026-04-01",
            ativo = true
        });
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<IdResponse>())!.Id;
    }

    private static async Task<List<MovimentacaoResumo>> ListarRealizadasAsync(HttpClient client, string recurso, Guid contaId)
    {
        var lista = await client.GetFromJsonAsync<MovimentacaoListResponse>("/api/v1/movimentacoes?pageSize=100");
        return lista!.Items
            .Where(x => x.Natureza == "Realizada")
            .Where(x => recurso == "contas-pagar" ? x.ContaPagarId == contaId : x.ContaReceberId == contaId)
            .ToList();
    }

    private sealed record IdResponse(Guid Id);
    private sealed record ContaDetalhe(Guid Id, string StatusCodigo, decimal ValorLiquido, decimal? ValorPago);
    private sealed record MovimentacaoListResponse(IReadOnlyCollection<MovimentacaoResumo> Items);
    private sealed record MovimentacaoResumo(
        Guid Id, string Tipo, string Natureza, string StatusCodigo, decimal Valor,
        Guid? ContaBancariaId, Guid? ContaPagarId, Guid? ContaReceberId);
}
