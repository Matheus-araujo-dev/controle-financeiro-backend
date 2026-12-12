using System.Net;
using System.Net.Http.Json;
using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Application.Common.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ControleFinanceiro.Api.Tests.Financeiro;

/// <summary>
/// INT-06: liquidar/estornar a conta gerada no fechamento da fatura deve alcançar exatamente os
/// itens que a própria fatura lista (competência derivada do vencimento), e não os que a
/// <c>DataEmissao</c> sugere.
/// </summary>
public sealed class LiquidacaoFaturaCompetenciaTests(CustomWebApplicationFactory factory)
    : IClassFixture<CustomWebApplicationFactory>
{
    private const int DiaFechamento = 29;
    private const int DiaVencimento = 10;

    [Fact]
    public async Task LiquidarContaDaFatura_CompraParceladaEmFimDeMes_LiquidaSomenteAParcelaDaCompetencia()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        await ConfigurarCartaoAsync(fixture);

        // Compra em 30/01 com fechamento dia 29: parcelas nas competências 02, 03 e 04.
        // A emissão da 2ª parcela é truncada para 28/02, que pela DataEmissao cairia de novo em 02.
        (await client.PostAsJsonAsync("/api/v1/contas-pagar", new
        {
            dataEmissao = "2027-01-30",
            dataVencimento = "2027-03-10",
            recebedorId = fixture.RecebedorId,
            formaPagamentoId = fixture.FormaPagamentoCartaoId,
            cartaoId = fixture.CartaoId,
            valorOriginal = 300m,
            quantidadeParcelas = 3,
            descricao = "Compra fim de mes",
            rateios = new[] { new { contaGerencialId = fixture.ContaGerencialDespesaId, valor = 300m } }
        })).EnsureSuccessStatusCode();

        var faturaId = await ObterFaturaIdAsync(client, "2027-02");
        (await client.PostAsync($"/api/v1/faturas/{faturaId}/fechar", null)).EnsureSuccessStatusCode();
        var contaFaturaId = await ObterContaDaFaturaAsync(faturaId);

        var liquidar = await client.PostAsJsonAsync($"/api/v1/contas-pagar/{contaFaturaId}/liquidar", new
        {
            dataLiquidacao = "2027-03-10",
            contaBancariaId = fixture.ContaBancariaId,
            valorLiquidacao = 100m
        });
        liquidar.StatusCode.Should().Be(HttpStatusCode.OK);

        var parcelas = await ListarParcelasAsync(client, "Compra fim de mes");
        parcelas.Select(x => x.StatusCodigo).Should().Equal("LIQUIDADA", "EM_FATURA", "EM_FATURA");
    }

    [Fact]
    public async Task LiquidarEEstornarContaDaFatura_CompraComDataCompraDiferenteDaEmissao_AlcancaOItemDaFatura()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        await ConfigurarCartaoAsync(fixture);

        // Emissão em 05/01 (competência 01 pela emissão), mas a compra é de 30/01: fatura 02.
        (await client.PostAsJsonAsync("/api/v1/contas-pagar", new
        {
            dataEmissao = "2027-01-05",
            dataCompra = "2027-01-30",
            dataVencimento = "2027-03-10",
            recebedorId = fixture.RecebedorId,
            formaPagamentoId = fixture.FormaPagamentoCartaoId,
            cartaoId = fixture.CartaoId,
            valorOriginal = 120m,
            quantidadeParcelas = 1,
            descricao = "Compra data divergente",
            rateios = new[] { new { contaGerencialId = fixture.ContaGerencialDespesaId, valor = 120m } }
        })).EnsureSuccessStatusCode();

        var faturaId = await ObterFaturaIdAsync(client, "2027-02");
        (await client.PostAsync($"/api/v1/faturas/{faturaId}/fechar", null)).EnsureSuccessStatusCode();
        var contaFaturaId = await ObterContaDaFaturaAsync(faturaId);

        (await client.PostAsJsonAsync($"/api/v1/contas-pagar/{contaFaturaId}/liquidar", new
        {
            dataLiquidacao = "2027-03-10",
            contaBancariaId = fixture.ContaBancariaId,
            valorLiquidacao = 120m
        })).StatusCode.Should().Be(HttpStatusCode.OK);

        (await ListarParcelasAsync(client, "Compra data divergente")).Single().StatusCodigo.Should().Be("LIQUIDADA");

        (await client.PostAsync($"/api/v1/contas-pagar/{contaFaturaId}/estornar", null))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        (await ListarParcelasAsync(client, "Compra data divergente")).Single().StatusCodigo.Should().Be("EM_FATURA");
    }

    private async Task ConfigurarCartaoAsync(FinancialFixtureSeed.FixtureIds fixture)
    {
        using var scope = factory.Services.CreateWorkspaceScope();
        var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
        var cartao = await db.Cartoes.SingleAsync(c => c.Id == fixture.CartaoId);
        cartao.Atualizar(cartao.Nome, cartao.Bandeira, cartao.NumeroFinal, DiaFechamento, DiaVencimento,
            fixture.ContaBancariaId, 5000m, true,
            recebedorPadraoFaturaId: fixture.RecebedorId,
            formaPagamentoPadraoFaturaId: fixture.FormaPagamentoManualId);
        await db.SaveChangesAsync(CancellationToken.None);
    }

    private async Task<Guid> ObterContaDaFaturaAsync(Guid faturaId)
    {
        using var scope = factory.Services.CreateWorkspaceScope();
        var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
        return await db.ContasPagar
            .Where(x => x.FaturaCartaoId == faturaId && !x.CartaoId.HasValue)
            .Select(x => x.Id)
            .SingleAsync();
    }

    private static async Task<Guid> ObterFaturaIdAsync(HttpClient client, string competencia)
    {
        var faturas = await client.GetFromJsonAsync<FaturaListResponse>("/api/v1/faturas?pageSize=50");
        return faturas!.Items.Single(x => x.Competencia == competencia).Id;
    }

    private async Task<List<ParcelaResumo>> ListarParcelasAsync(HttpClient client, string descricao)
    {
        List<Guid> ids;
        using (var scope = factory.Services.CreateWorkspaceScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
            ids = await db.ContasPagar
                .Where(x => x.Descricao.StartsWith(descricao))
                .OrderBy(x => x.NumeroParcela)
                .Select(x => x.Id)
                .ToListAsync();
        }

        var parcelas = new List<ParcelaResumo>(ids.Count);
        foreach (var id in ids)
            parcelas.Add((await client.GetFromJsonAsync<ParcelaResumo>($"/api/v1/contas-pagar/{id}"))!);
        return parcelas;
    }

    private sealed record FaturaListResponse(List<FaturaItem> Items);
    private sealed record FaturaItem(Guid Id, string Competencia);
    private sealed record ParcelaResumo(Guid Id, int NumeroParcela, string StatusCodigo);
}
