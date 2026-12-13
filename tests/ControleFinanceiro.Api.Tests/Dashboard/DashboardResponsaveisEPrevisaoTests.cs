using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ControleFinanceiro.Api.Tests.Financeiro;
using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Contracts.Dashboard;
using ControleFinanceiro.Contracts.Financeiro.Movimentacoes;
using FluentAssertions;

namespace ControleFinanceiro.Api.Tests.Dashboard;

// Cobre caminhos do DashboardAppService que agregam/ordenam por decimal — só testáveis em PostgreSQL
// real, não no SQLite: ranking por responsável e central de previsão.
public sealed class DashboardResponsaveisEPrevisaoTests(CustomWebApplicationFactory factory)
    : IClassFixture<CustomWebApplicationFactory>
{
    private readonly CustomWebApplicationFactory _factory = factory;

    private static async Task SeedLancamentosAsync(HttpClient client, FinancialFixtureSeed.FixtureIds fixture)
    {
        await client.PostAsJsonAsync("/api/v1/contas-pagar", new
        {
            dataEmissao = "2026-04-03",
            pagadorId = fixture.MembroId,
            recebedorId = fixture.RecebedorId,
            dataVencimento = "2026-04-20",
            formaPagamentoId = fixture.FormaPagamentoManualId,
            valorOriginal = 300m,
            valorDesconto = 0m,
            valorJuros = 0m,
            valorMulta = 0m,
            quantidadeParcelas = 1,
            descricao = "Gasto responsável",
            rateios = new[] { new { contaGerencialId = fixture.ContaGerencialDespesaId, valor = 300m } }
        });

        await client.PostAsJsonAsync("/api/v1/contas-receber", new
        {
            dataEmissao = "2026-04-03",
            recebedorId = fixture.MembroId,
            pagadorId = fixture.PagadorId,
            dataVencimento = "2026-04-22",
            formaPagamentoId = fixture.FormaPagamentoManualId,
            valorOriginal = 500m,
            valorDesconto = 0m,
            valorJuros = 0m,
            valorMulta = 0m,
            quantidadeParcelas = 1,
            descricao = "Receita responsável",
            rateios = new[] { new { contaGerencialId = fixture.ContaGerencialReceitaId, valor = 500m } }
        });
    }

    [Fact]
    public async Task ResponsaveisResumo_DeveSomarDespesaEReceitaDoResponsavel()
    {
        await _factory.ResetDatabaseAsync();
        using var client = _factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        await SeedLancamentosAsync(client, fixture);

        var resumo = await client.ObterAsync<DashboardResponsavelResumoResponse>("/api/v1/dashboard/responsaveis/resumo?mesReferencia=2026-04");

        resumo.TotalDespesas.Should().Be(300m);
        resumo.TotalReceitas.Should().Be(500m);
        var membro = resumo.Itens.Should().ContainSingle(i => i.ResponsavelId == fixture.MembroId).Subject;
        membro.TotalDespesas.Should().Be(300m);
        membro.TotalReceitas.Should().Be(500m);
        membro.SaldoLiquido.Should().Be(200m);
        membro.QuantidadeLancamentos.Should().Be(2);
    }

    [Fact]
    public async Task CentralPrevisaoResumoEItens_DevemTrazerOsLancamentosPrevistosDoMes()
    {
        await _factory.ResetDatabaseAsync();
        using var client = _factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        await SeedLancamentosAsync(client, fixture);

        var resumo = await client.ObterAsync<DashboardCentralPrevisaoResumoResponse>("/api/v1/dashboard/central-previsao/resumo?mesReferencia=2026-04");
        resumo.DataInicial.Should().Be(new DateOnly(2026, 4, 1));
        resumo.Itens.Where(i => i.TipoMovimentacao == TipoMovimentacaoResponse.Saida).Sum(i => i.ValorTotal).Should().Be(300m);
        resumo.Itens.Where(i => i.TipoMovimentacao == TipoMovimentacaoResponse.Entrada).Sum(i => i.ValorTotal).Should().Be(500m);
        resumo.Itens.Should().Contain(i => i.Data == new DateOnly(2026, 4, 20) && i.ValorTotal == 300m);
        resumo.Itens.Should().Contain(i => i.Data == new DateOnly(2026, 4, 22) && i.ValorTotal == 500m);

        var itens = await client.ObterAsync<DashboardCentralPrevisaoItensResponse>("/api/v1/dashboard/central-previsao/itens?mesReferencia=2026-04");
        itens.Itens.Select(i => (i.Descricao, i.Valor, i.Data)).Should().BeEquivalentTo(new[]
        {
            ("Gasto responsável", 300m, new DateOnly(2026, 4, 20)),
            ("Receita responsável", 500m, new DateOnly(2026, 4, 22)),
        });
    }

    [Fact]
    public async Task ContasGerenciaisResumo_ComTipoReceita_DeveTrazerSoAReceita()
    {
        await _factory.ResetDatabaseAsync();
        using var client = _factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        await SeedLancamentosAsync(client, fixture);

        var resumo = await client.ObterAsync<DashboardContaGerencialResumoResponse>(
            "/api/v1/dashboard/contas-gerenciais/resumo?mesReferencia=2026-04&tipo=Receita");

        resumo.TotalReceitas.Should().Be(500m);
        resumo.TotalDespesas.Should().Be(0m);
        var item = resumo.Itens.Should().ContainSingle().Subject;
        item.ContaGerencialId.Should().Be(fixture.ContaGerencialReceitaId);
        item.ValorTotal.Should().Be(500m);
        item.QuantidadeLancamentos.Should().Be(1);
    }
}
