using System.Net;
using System.Net.Http.Json;
using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Contracts.Financeiro.ContasReceber;
using FluentAssertions;

namespace ControleFinanceiro.Api.Tests.Financeiro;

public sealed class ContasReceberRecorrenciaTests(CustomWebApplicationFactory factory)
    : IClassFixture<CustomWebApplicationFactory>
{
    private readonly CustomWebApplicationFactory _factory = factory;

    private sealed record Conta(Guid Id);

    private static async Task<Guid> CriarRecorrenteAsync(HttpClient client, FinancialFixtureSeed.FixtureIds fixture)
    {
        var resp = await client.PostAsJsonAsync("/api/v1/contas-receber", new
        { recebedorId = fixture.MembroId,
            dataEmissao = "2026-04-04",
            pagadorId = fixture.PagadorId,
            dataVencimento = "2026-04-15",
            formaPagamentoId = fixture.FormaPagamentoManualId,
            valorOriginal = 1200m,
            valorDesconto = 0m,
            valorJuros = 0m,
            valorMulta = 0m,
            quantidadeParcelas = 1,
            descricao = "Mensalidade recorrente",
            rateios = new[] { new { contaGerencialId = fixture.ContaGerencialReceitaId, valor = 1200m } },
            recorrencia = new
            {
                tipoPeriodicidade = "Mensal",
                tipoDia = "DiaFixo",
                diaOrdemMensal = 15,
                dataInicio = (string?)null,
                dataFim = "2026-12-01",
                permiteEdicaoOcorrenciaIndividual = false,
                observacao = (string?)null
            }
        });
        resp.StatusCode.Should().Be(HttpStatusCode.Created);
        return (await resp.Content.ReadFromJsonAsync<Conta>())!.Id;
    }

    [Fact]
    public async Task GerarOcorrenciasAlterarFuturasPausarEEncerrar()
    {
        await _factory.ResetDatabaseAsync();
        using var client = _factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        var id = await CriarRecorrenteAsync(client, fixture);

        var gerar = await client.PostAsJsonAsync($"/api/v1/contas-receber/{id}/gerar-ocorrencias", new { ateData = "2026-08-01" });
        gerar.StatusCode.Should().Be(HttpStatusCode.OK);
        var geradas = await OcorrenciasAsync(client);
        geradas.Select(o => o.DataVencimento).Should().Equal(
            // Mensal no dia 15, de abril até o mês da data fim (dezembro), dentro do horizonte de geração.
            new DateOnly(2026, 4, 15), new DateOnly(2026, 5, 15), new DateOnly(2026, 6, 15), new DateOnly(2026, 7, 15), new DateOnly(2026, 8, 15), new DateOnly(2026, 9, 15), new DateOnly(2026, 10, 15), new DateOnly(2026, 11, 15), new DateOnly(2026, 12, 15));
        geradas.Should().OnlyContain(o => o.ValorLiquido == 1200m);

        var alterar = await client.PostAsJsonAsync($"/api/v1/contas-receber/{id}/alterar-futuras", new
        {
            id,
            dataEmissao = "2026-04-04",
            recebedorId = fixture.RecebedorId,
            pagadorId = fixture.PagadorId,
            dataVencimento = "2026-04-15",
            formaPagamentoId = fixture.FormaPagamentoManualId,
            valorOriginal = 1300m,
            valorDesconto = 0m,
            valorJuros = 0m,
            valorMulta = 0m,
            quantidadeParcelas = 1,
            descricao = "Mensalidade reajustada",
            rateios = new[] { new { contaGerencialId = fixture.ContaGerencialReceitaId, valor = 1300m } }
        });
        alterar.StatusCode.Should().Be(HttpStatusCode.OK);
        var alteradas = await OcorrenciasAsync(client);
        alteradas.Should().HaveCount(geradas.Count);
        alteradas.Should().OnlyContain(o => o.ValorLiquido == 1300m && o.Descricao == "Mensalidade reajustada");

        var pausar = await client.PostAsync($"/api/v1/contas-receber/{id}/pausar-recorrencia", content: null);
        pausar.StatusCode.Should().Be(HttpStatusCode.OK);

        var encerrar = await client.PostAsJsonAsync($"/api/v1/contas-receber/{id}/encerrar-recorrencia", new { dataFim = "2026-06-01" });
        encerrar.StatusCode.Should().Be(HttpStatusCode.OK);

        await client.PostAsJsonAsync($"/api/v1/contas-receber/{id}/gerar-ocorrencias", new { ateData = "2026-12-31" });
        var finais = await OcorrenciasAsync(client);
        finais.Should().HaveCount(geradas.Count, "recorrência pausada e encerrada não gera novas ocorrências");
        finais.Where(o => o.DataVencimento > new DateOnly(2026, 6, 1)).Should().OnlyContain(o => o.StatusCodigo == "CANCELADA");
        finais.Where(o => o.DataVencimento <= new DateOnly(2026, 6, 1)).Should().OnlyContain(o => o.StatusCodigo != "CANCELADA");
    }

    private static async Task<List<ContaReceberResumoResponse>> OcorrenciasAsync(HttpClient client)
    {
        var pagina = await client.GetFromJsonAsync<ListaContas>("/api/v1/contas-receber?pageSize=100&dataVencimentoInicial=2026-01-01&dataVencimentoFinal=2027-12-31");
        return [.. pagina!.Items.Where(c => c.Descricao.StartsWith("Mensalidade", StringComparison.Ordinal)).OrderBy(c => c.DataVencimento)];
    }

    private sealed record ListaContas(IReadOnlyCollection<ContaReceberResumoResponse> Items);

    [Fact]
    public async Task EncerrarRecorrencia_Inexistente_DeveRetornar404()
    {
        await _factory.ResetDatabaseAsync();
        using var client = _factory.CreateClient();

        var resp = await client.PostAsJsonAsync($"/api/v1/contas-receber/{Guid.NewGuid()}/encerrar-recorrencia", new { dataFim = "2026-06-01" });

        resp.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }
}
