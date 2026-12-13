using System.Net;
using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Contracts.Financeiro.Faturas;
using ControleFinanceiro.Domain.Financeiro;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ControleFinanceiro.Api.Tests.Financeiro;

/// <summary>
/// TST-06: pagamentos simultâneos da mesma fatura (duplo clique, duas abas) registram uma única saída.
/// </summary>
public sealed class FaturaPagamentoConcorrenteTests(CustomWebApplicationFactory factory) : IClassFixture<CustomWebApplicationFactory>
{
    [Fact]
    public async Task PagarAMesmaFatura_EmParalelo_SoUmPagamentoValeEUmaUnicaSaida()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var f = await FinancialFixtureSeed.CreateAsync(client);
        await client.CriarCompraCartaoAsync(f, new DateOnly(2026, 4, 5), 100m, "Compra A");
        await client.CriarCompraCartaoAsync(f, new DateOnly(2026, 4, 9), 50m, "Compra B");
        var fatura = (await client.ObterAsync<FaturaListResponse>("/api/v1/faturas")).Items.Single(x => x.Competencia == "2026-04");

        var pedido = new PagarFaturaRequest(new DateOnly(2026, 4, 20), f.ContaBancariaId, "duplo clique");
        using var largada = new SemaphoreSlim(0);
        var tarefas = Enumerable.Range(0, 4).Select(async _ =>
        {
            using var c = factory.CreateClient();
            await largada.WaitAsync();
            return await c.EnviarAsync($"/api/v1/faturas/{fatura.Id}/pagar", pedido);
        }).ToArray();
        largada.Release(tarefas.Length);
        var respostas = await Task.WhenAll(tarefas);

        respostas.Count(r => r.StatusCode == HttpStatusCode.OK).Should().Be(1,
            string.Join(" | ", respostas.Select(r => (int)r.StatusCode)));
        respostas.Where(r => r.StatusCode != HttpStatusCode.OK)
            .Should().OnlyContain(r => r.StatusCode == HttpStatusCode.Conflict || r.StatusCode == HttpStatusCode.BadRequest);

        await using var escopo = factory.Services.CreateWorkspaceAsyncScope();
        var db = escopo.ServiceProvider.GetRequiredService<IAppDbContext>();
        var saidas = await db.MovimentacoesFinanceiras.AsNoTracking()
            .Where(m => m.FaturaCartaoId == fatura.Id && m.StatusMovimentacaoId != StatusMovimentacao.CanceladaId)
            .ToListAsync();
        saidas.Should().ContainSingle().Which.Valor.Should().Be(150m);

        var detalhe = await client.ObterAsync<FaturaDetalheResponse>($"/api/v1/faturas/{fatura.Id}");
        detalhe.StatusCodigo.Should().Be("PAGA");
        detalhe.Itens.Should().OnlyContain(i => i.StatusCodigo == "LIQUIDADA");
    }
}
