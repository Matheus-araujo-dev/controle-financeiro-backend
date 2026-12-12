using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ControleFinanceiro.Api.Tests.Financeiro;
using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Domain.Financeiro;
using ControleFinanceiro.Domain.ImportacoesWhatsapp;
using ControleFinanceiro.SharedKernel.Common;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ControleFinanceiro.Api.Tests.Dashboard;

/// <summary>
/// INT-16: a despesa de cartão é contada uma única vez em todos os dashboards — pelos itens da
/// fatura. A conta consolidada que paga a fatura (sem cartão, com <c>FaturaCartaoId</c>) não soma.
/// </summary>
public sealed class DashboardDespesaCartaoUnicaTests(CustomWebApplicationFactory factory)
    : IClassFixture<CustomWebApplicationFactory>
{
    private static DateOnly MesAtual => new(DatasNegocio.Hoje.Year, DatasNegocio.Hoje.Month, 1);
    private static string Mes => MesAtual.ToString("yyyy-MM", CultureInfo.InvariantCulture);

    [Fact]
    public async Task FaturaComContaConsolidada_DespesaAparecUmaVezEmTodosOsDashboards()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        await ConfigurarCartaoComPagamentoPadraoAsync(fixture);

        var compra = await client.PostAsJsonAsync("/api/v1/contas-pagar", new
        {
            dataEmissao = MesAtual.AddDays(1), dataVencimento = MesAtual.AddDays(19),
            pagadorId = fixture.MembroId, recebedorId = fixture.RecebedorId,
            formaPagamentoId = fixture.FormaPagamentoCartaoId, cartaoId = fixture.CartaoId,
            valorOriginal = 300m, quantidadeParcelas = 1, descricao = "Compra no cartão",
            rateios = new[] { new { contaGerencialId = fixture.ContaGerencialDespesaId, valor = 300m } }
        });
        compra.StatusCode.Should().Be(HttpStatusCode.Created, await compra.Content.ReadAsStringAsync());

        Guid faturaId;
        using (var scope = factory.Services.CreateWorkspaceScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
            faturaId = await db.FaturasCartao.Select(x => x.Id).SingleAsync();
        }

        (await client.PostAsync($"/api/v1/faturas/{faturaId}/fechar", null)).EnsureSuccessStatusCode();

        // A aprovação de importação grava a conta consolidada com os rateios agregados dos itens.
        using (var scope = factory.Services.CreateWorkspaceScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
            var consolidada = await db.ContasPagar.SingleAsync(x => x.FaturaCartaoId == faturaId && x.CartaoId == null);
            consolidada.AtualizarValorLiquido(300m, [RateioPlano.CreateSigned(fixture.ContaGerencialDespesaId, 300m)]);
            db.RateiosContaGerencial.AddRange(consolidada.Rateios);
            await db.SaveChangesAsync(CancellationToken.None);
        }

        var gerenciais = await client.GetFromJsonAsync<JsonElement>(
            $"/api/v1/dashboard/contas-gerenciais/resumo?mesReferencia={Mes}");
        gerenciais.GetProperty("totalDespesas").GetDecimal().Should().Be(300m);

        var responsaveis = await client.GetFromJsonAsync<JsonElement>(
            $"/api/v1/dashboard/responsaveis/resumo?mesReferencia={Mes}");
        responsaveis.GetProperty("totalDespesas").GetDecimal().Should().Be(300m);

        var comparativo = await client.GetFromJsonAsync<JsonElement>("/api/v1/dashboard/comparativo-mensal?meses=2");
        comparativo.GetProperty("itens").EnumerateArray()
            .Single(x => x.GetProperty("competencia").GetString() == Mes)
            .GetProperty("despesas").GetDecimal().Should().Be(300m);

        var central = await client.GetFromJsonAsync<JsonElement>(
            $"/api/v1/dashboard/central-previsao/resumo?mesReferencia={Mes}");
        SomarSaidas(central).Should().Be(300m);
    }

    [Fact]
    public async Task CompraImportadaJaMaterializada_NaoEhContadaDeNovoNaCentralDePrevisao()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);

        var compra = await client.PostAsJsonAsync("/api/v1/contas-pagar", new
        {
            dataEmissao = MesAtual.AddDays(1), dataVencimento = MesAtual.AddDays(19),
            pagadorId = fixture.MembroId, recebedorId = fixture.RecebedorId,
            formaPagamentoId = fixture.FormaPagamentoCartaoId, cartaoId = fixture.CartaoId,
            valorOriginal = 120m, quantidadeParcelas = 1, descricao = "Compra importada",
            rateios = new[] { new { contaGerencialId = fixture.ContaGerencialDespesaId, valor = 120m } }
        });
        compra.StatusCode.Should().Be(HttpStatusCode.Created, await compra.Content.ReadAsStringAsync());
        var contaId = (await compra.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        using (var scope = factory.Services.CreateWorkspaceScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
            var importacaoId = AdicionarCompraImportadaConfirmada(db, MesAtual.AddDays(1), MesAtual.AddDays(19), 120m,
                fixture.ContaGerencialDespesaId, fixture.MembroId);
            var conta = await db.ContasPagar.SingleAsync(x => x.Id == contaId);
            conta.VincularOrigemImportacao(importacaoId);
            await db.SaveChangesAsync(CancellationToken.None);
        }

        var central = await client.GetFromJsonAsync<JsonElement>(
            $"/api/v1/dashboard/central-previsao/resumo?mesReferencia={Mes}");
        SomarSaidas(central).Should().Be(120m, "a compra materializada já está nas contas a pagar");
    }

    private static decimal SomarSaidas(JsonElement resumo) =>
        resumo.GetProperty("itens").EnumerateArray()
            .Where(x => x.GetProperty("tipoMovimentacao").GetString() == "Saida")
            .Sum(x => x.GetProperty("valorTotal").GetDecimal());

    private async Task ConfigurarCartaoComPagamentoPadraoAsync(FinancialFixtureSeed.FixtureIds fixture)
    {
        using var scope = factory.Services.CreateWorkspaceScope();
        var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
        var cartao = await db.Cartoes.SingleAsync(c => c.Id == fixture.CartaoId);
        cartao.Atualizar(cartao.Nome, cartao.Bandeira, cartao.NumeroFinal, cartao.DiaFechamentoFatura, cartao.DiaVencimentoFatura,
            fixture.ContaBancariaId, 5000m, true,
            recebedorPadraoFaturaId: fixture.RecebedorId,
            formaPagamentoPadraoFaturaId: fixture.FormaPagamentoManualId);
        await db.SaveChangesAsync(CancellationToken.None);
    }

    private static Guid AdicionarCompraImportadaConfirmada(
        IAppDbContext db, DateOnly dataIdentificada, DateOnly dataVencimento, decimal valor, Guid contaGerencialId, Guid responsavelId)
    {
        var importacao = ImportacaoWhatsapp.CriarRecebida(
            TipoOrigemImportacaoWhatsapp.Pdf, "5511999998888", "Compra importada", "fatura.pdf", null, "application/pdf");
        importacao.MarcarEmProcessamento();
        importacao.RegistrarExtracaoComSucesso(0.95m);
        var payload =
            $$"""
            {
              "descricao":"Compra importada",
              "valor":{{valor.ToString(CultureInfo.InvariantCulture)}},
              "dataIdentificada":"{{dataIdentificada:yyyy-MM-dd}}",
              "dataVencimento":"{{dataVencimento:yyyy-MM-dd}}",
              "tipoMovimentacaoSugerido":"Saida",
              "emissor":"BRADESCO",
              "cartaoFinal":"2892",
              "portador":"Cliente Exemplo"
            }
            """;
        var item = ItemImportadoWhatsapp.Criar(importacao.Id, TipoSugestaoImportacaoWhatsapp.CompraCartao, payload, null);
        importacao.SubstituirItens([item]);
        item.Confirmar("Compra importada", null, contaGerencialId, responsavelId, null, false);
        importacao.AtualizarStatusRevisao();
        importacao.AprovarRevisao();
        db.ImportacoesWhatsapp.Add(importacao);
        db.ItensImportadosWhatsapp.Add(item);
        return importacao.Id;
    }
}
