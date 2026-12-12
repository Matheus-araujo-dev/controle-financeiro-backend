using System.Net;
using System.Net.Http.Json;
using ControleFinanceiro.Api.Tests.Infrastructure;
using FluentAssertions;

namespace ControleFinanceiro.Api.Tests.Financeiro;

/// <summary>
/// ARQ-06: contas a receber seguem as mesmas regras de contas a pagar nos pontos em que o código
/// das duas tinha divergido.
/// </summary>
public sealed class ContasReceberParidadeTests(CustomWebApplicationFactory factory) : IClassFixture<CustomWebApplicationFactory>
{
    private readonly CustomWebApplicationFactory _factory = factory;

    private sealed record Conta(Guid Id, string Descricao, decimal ValorLiquido, int NumeroParcela, DateOnly DataVencimento, bool EhRecorrente);

    private sealed record Lista(IReadOnlyCollection<Conta> Items);

    [Fact]
    public async Task Put_QuandoContaRecebeRecorrencia_DeveGerarAsOcorrenciasNaMesmaGravacao()
    {
        await _factory.ResetDatabaseAsync();
        using var client = _factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);

        var criada = await CriarAsync(client, fixture, "Aluguel sala", 300m);

        var put = await client.PutAsJsonAsync($"/api/v1/contas-receber/{criada.Id}", Corpo(criada.Id, fixture, "Aluguel sala", 300m, 1, new
        {
            tipoPeriodicidade = "Mensal",
            tipoDia = "DiaFixo",
            diaOrdemMensal = 25,
            dataInicio = (string?)null,
            dataFim = "2026-06-01",
            permiteEdicaoOcorrenciaIndividual = true
        }));
        put.StatusCode.Should().Be(HttpStatusCode.OK, await put.Content.ReadAsStringAsync());

        // Sem chamar gerar-ocorrencias: abril (original) + maio + junho.
        var lista = await client.GetFromJsonAsync<Lista>("/api/v1/contas-receber?search=Aluguel%20sala");
        lista!.Items.Should().HaveCount(3);
        lista.Items.Should().OnlyContain(c => c.EhRecorrente);
    }

    [Fact]
    public async Task Liquidar_ComAtualizarRecorrencia_DeveAtualizarOValorDasOcorrenciasFuturas()
    {
        await _factory.ResetDatabaseAsync();
        using var client = _factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);

        var criada = await CriarAsync(client, fixture, "Mensalidade aula", 300m, new
        {
            tipoPeriodicidade = "Mensal",
            tipoDia = "DiaFixo",
            diaOrdemMensal = 25,
            dataInicio = (string?)null,
            dataFim = "2026-07-01",
            permiteEdicaoOcorrenciaIndividual = true
        });
        (await client.PostAsJsonAsync($"/api/v1/contas-receber/{criada.Id}/gerar-ocorrencias", new { ateData = "2026-07-31" }))
            .EnsureSuccessStatusCode();

        var liquidar = await client.PostAsJsonAsync($"/api/v1/contas-receber/{criada.Id}/liquidar", new
        {
            valorLiquidacao = 350m,
            dataLiquidacao = "2026-04-25",
            contaBancariaId = fixture.ContaBancariaId,
            atualizarValorConta = true,
            atualizarRecorrencia = true
        });
        liquidar.StatusCode.Should().Be(HttpStatusCode.OK, await liquidar.Content.ReadAsStringAsync());

        var lista = await client.GetFromJsonAsync<Lista>("/api/v1/contas-receber?search=Mensalidade%20aula");
        lista!.Items.Should().HaveCountGreaterThan(1);
        lista.Items.Should().OnlyContain(c => c.ValorLiquido == 350m);
    }

    [Fact]
    public async Task Put_NaPrimeiraParcela_DevePropagarParaAsParcelasSeguintes()
    {
        await _factory.ResetDatabaseAsync();
        using var client = _factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);

        var criada = await CriarAsync(client, fixture, "Venda parcelada", 300m, quantidadeParcelas: 3);
        var parcelas = (await client.GetFromJsonAsync<Lista>("/api/v1/contas-receber?search=Venda%20parcelada"))!.Items;
        parcelas.Should().HaveCount(3);
        var primeira = parcelas.Single(p => p.NumeroParcela == 1);

        var put = await client.PutAsJsonAsync($"/api/v1/contas-receber/{primeira.Id}",
            Corpo(primeira.Id, fixture, "Venda parcelada ajustada", primeira.ValorLiquido, 3, null, primeira.DataVencimento));
        put.StatusCode.Should().Be(HttpStatusCode.OK, await put.Content.ReadAsStringAsync());

        var depois = (await client.GetFromJsonAsync<Lista>("/api/v1/contas-receber?search=Venda%20parcelada"))!.Items;
        depois.Should().HaveCount(3);
        depois.Should().OnlyContain(p => p.Descricao == "Venda parcelada ajustada");
        _ = criada;
    }

    [Fact]
    public async Task Post_ComPagadorNaoMarcadoComoPagador_DeveRetornar400NoCampo()
    {
        await _factory.ResetDatabaseAsync();
        using var client = _factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);

        var pessoa = await client.PostAsJsonAsync("/api/v1/pessoas", new
        {
            nome = "Só fornecedor",
            tipoPessoa = "Juridica",
            ehPagador = false,
            ehRecebedor = true
        });
        pessoa.EnsureSuccessStatusCode();
        var pessoaId = (await pessoa.Content.ReadFromJsonAsync<IdResposta>())!.Id;

        var response = await client.PostAsJsonAsync("/api/v1/contas-receber", new
        {
            dataEmissao = "2026-04-04",
            pagadorId = pessoaId,
            dataVencimento = "2026-04-25",
            formaPagamentoId = fixture.FormaPagamentoManualId,
            valorOriginal = 100m,
            valorDesconto = 0m,
            valorJuros = 0m,
            valorMulta = 0m,
            quantidadeParcelas = 1,
            descricao = "Recebimento inválido",
            rateios = new[] { new { contaGerencialId = fixture.ContaGerencialReceitaId, valor = 100m } }
        });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync()).Should().Contain("PagadorId");
    }

    private sealed record IdResposta(Guid Id);

    private static async Task<Conta> CriarAsync(
        HttpClient client, FinancialFixtureSeed.FixtureIds fixture, string descricao, decimal valor,
        object? recorrencia = null, int quantidadeParcelas = 1)
    {
        var response = await client.PostAsJsonAsync("/api/v1/contas-receber", new
        {
            dataEmissao = "2026-04-04",
            recebedorId = fixture.RecebedorId,
            pagadorId = fixture.PagadorId,
            dataVencimento = "2026-04-25",
            formaPagamentoId = fixture.FormaPagamentoManualId,
            valorOriginal = valor,
            valorDesconto = 0m,
            valorJuros = 0m,
            valorMulta = 0m,
            quantidadeParcelas,
            descricao,
            rateios = new[] { new { contaGerencialId = fixture.ContaGerencialReceitaId, valor } },
            recorrencia
        });
        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<Conta>())!;
    }

    private static object Corpo(
        Guid id, FinancialFixtureSeed.FixtureIds fixture, string descricao, decimal valor, int quantidadeParcelas,
        object? recorrencia, DateOnly? vencimento = null) => new
    {
        id,
        dataEmissao = "2026-04-04",
        recebedorId = fixture.RecebedorId,
        pagadorId = fixture.PagadorId,
        dataVencimento = (vencimento ?? new DateOnly(2026, 4, 25)).ToString("yyyy-MM-dd"),
        formaPagamentoId = fixture.FormaPagamentoManualId,
        valorOriginal = valor,
        valorDesconto = 0m,
        valorJuros = 0m,
        valorMulta = 0m,
        quantidadeParcelas,
        descricao,
        rateios = new[] { new { contaGerencialId = fixture.ContaGerencialReceitaId, valor } },
        recorrencia
    };
}
