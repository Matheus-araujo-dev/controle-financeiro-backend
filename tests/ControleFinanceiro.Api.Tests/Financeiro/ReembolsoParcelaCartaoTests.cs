using System.Net;
using System.Net.Http.Json;
using ControleFinanceiro.Api.Tests.FinanceAI.Agente;
using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Domain.Financeiro;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ControleFinanceiro.Api.Tests.Financeiro;

/// <summary>
/// Reembolso de uma parcela de compra no cartão com "parcelar igual à origem": uma conta a receber por
/// parcela, com o valor da parcela, vinculada à parcela de origem e vencendo junto com a fatura dela.
/// Quem reembolsa não pode ser o recebedor.
/// </summary>
public sealed class ReembolsoParcelaCartaoTests(CustomWebApplicationFactory factory) : AgenteTestBase(factory)
{
    private sealed record IdPayload(Guid Id);

    private static async Task<Guid> CriarCompraCartaoAsync(HttpClient client, FinancialFixtureSeed.FixtureIds f, int parcelas, decimal valor)
    {
        var data = DatasNegocio.Hoje.ToString("yyyy-MM-dd");
        var resp = await client.PostAsJsonAsync("/api/v1/contas-pagar", new
        {
            dataEmissao = data, dataCompra = data, dataVencimento = data, recebedorId = f.RecebedorId,
            pagadorId = f.MembroId, formaPagamentoId = f.FormaPagamentoCartaoId, cartaoId = f.CartaoId,
            valorOriginal = valor, quantidadeParcelas = parcelas, descricao = "Fone",
            rateios = new[] { new { contaGerencialId = f.ContaGerencialDespesaId, valor } }
        });
        resp.StatusCode.Should().Be(HttpStatusCode.Created, await resp.Content.ReadAsStringAsync());
        return (await resp.Content.ReadFromJsonAsync<IdPayload>())!.Id;
    }

    [Fact]
    public async Task ParcelarIgual_NoCartao_UmaContaPorParcela_ComValorDaParcela_VencendoNaFatura()
    {
        var (scope, f) = await PrepararAsync();
        await using (scope)
        {
            using var client = Factory.CreateClient();
            var origem = await CriarCompraCartaoAsync(client, f, 4, 321.48m);

            // Valor por parcela 80,37 × 4 parcelas = 321,48 de total da série.
            var resp = await client.PostAsJsonAsync("/api/v1/reembolsos/contas-pagar", new
            {
                contaOrigemId = origem, parcelarIgual = true, valorTotal = 321.48m,
                pagadoresIds = new[] { f.PagadorId }, recebedorId = f.MembroId,
                formaPagamentoId = f.FormaPagamentoManualId, descricao = "Reembolso fone",
                rateios = new[] { new { contaGerencialId = f.ContaGerencialReceitaId, valor = 321.48m } }
            });
            resp.StatusCode.Should().Be(HttpStatusCode.Created, await resp.Content.ReadAsStringAsync());

            await using var leitura = NovoEscopo();
            var db = leitura.ServiceProvider.GetRequiredService<IAppDbContext>();
            var cartao = await db.Cartoes.AsNoTracking().SingleAsync(x => x.Id == f.CartaoId);
            var parcelas = await db.ContasPagar.AsNoTracking().Where(x => x.Descricao.StartsWith("Fone"))
                .OrderBy(x => x.NumeroParcela).ToListAsync();
            var reembolsos = await db.ContasReceber.AsNoTracking().Where(x => x.ContaVinculadaId != null)
                .OrderBy(x => x.NumeroParcela).ToListAsync();

            parcelas.Should().HaveCount(4);
            reembolsos.Should().HaveCount(4);
            reembolsos.Should().OnlyContain(r => r.ValorLiquido == 80.37m);
            reembolsos.Select(r => r.ContaVinculadaId).Should().Equal(parcelas.Select(p => (Guid?)p.Id));
            reembolsos.Select(r => r.DataVencimento).Should().Equal(parcelas.Select(p =>
                FaturaCartaoCompetencia.CalcularPorDataVencimento(p.DataVencimento, cartao.DiaFechamentoFatura, cartao.DiaVencimentoFatura).DataVencimento));
        }
    }

    [Fact]
    public async Task RecebedorQueTambemEPagador_DeveRetornar400()
    {
        var (scope, f) = await PrepararAsync();
        await using (scope)
        {
            using var client = Factory.CreateClient();
            var origem = await CriarCompraCartaoAsync(client, f, 1, 100m);

            var resp = await client.PostAsJsonAsync("/api/v1/reembolsos/contas-pagar", new
            {
                contaOrigemId = origem, parcelarIgual = false, valorTotal = 100m,
                pagadoresIds = new[] { f.PagadorId }, recebedorId = f.PagadorId,
                formaPagamentoId = f.FormaPagamentoManualId,
                dataVencimento = DatasNegocio.Hoje.ToString("yyyy-MM-dd"), descricao = "Reembolso",
                rateios = new[] { new { contaGerencialId = f.ContaGerencialReceitaId, valor = 100m } }
            });
            resp.StatusCode.Should().Be(HttpStatusCode.BadRequest);
            (await resp.Content.ReadAsStringAsync()).Should().Contain("não pode ser pagador e recebedor");
        }
    }
}
