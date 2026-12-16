using System.Net;
using System.Net.Http.Json;
using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Contracts.Financeiro.Common;
using ControleFinanceiro.Contracts.Financeiro.ContasPagar;
using ControleFinanceiro.Contracts.Financeiro.ContasReceber;
using ControleFinanceiro.Domain.Financeiro;
using ControleFinanceiro.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ControleFinanceiro.Api.Tests.Financeiro;

/// <summary>
/// A categoria (rateio) é só classificação: pode ser corrigida em conta liquidada, em item de fatura
/// fechada/paga e em mês fechado, sem estorno. Os demais campos continuam travados.
/// </summary>
public sealed class AlterarCategoriaLancamentoTests(CustomWebApplicationFactory factory)
    : IClassFixture<CustomWebApplicationFactory>
{
    [Fact]
    public async Task ContaLiquidada_TrocaDeCategoria_DeveGravarSemMudarValorNemStatus_EAuditar()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        var conta = await client.CriarContaPagarAsync(ApiTestClient.NovaContaPagar(
            fixture, 100m, new DateOnly(2027, 5, 2), new DateOnly(2027, 5, 10), "Conta liquidada categoria"));
        await LiquidarAsync(client, conta.Id, fixture.ContaBancariaId, 100m);

        var resposta = await client.PutAsJsonAsync($"/api/v1/contas-pagar/{conta.Id}/categoria",
            new AlterarCategoriaLancamentoRequest(
            [
                new RateioRequest(fixture.ContaGerencialAdministrativaId, 60m),
                new RateioRequest(fixture.ContaGerencialDespesaId, 40m)
            ]), ApiTestClient.Json);
        var detalhe = await resposta.LerAsync<ContaPagarDetalheResponse>();

        detalhe.Rateios.Select(r => (r.ContaGerencialId, r.Valor)).Should().BeEquivalentTo(
            [(fixture.ContaGerencialAdministrativaId, 60m), (fixture.ContaGerencialDespesaId, 40m)]);
        detalhe.ValorLiquido.Should().Be(100m);

        using var scope = factory.Services.CreateWorkspaceScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var gravada = await db.ContasPagar.AsNoTracking().SingleAsync(x => x.Id == conta.Id);
        gravada.StatusContaId.Should().Be(StatusConta.LiquidadaId);
        gravada.ValorLiquido.Should().Be(100m);
        var trilha = await db.AuditTrailEntries.AsNoTracking()
            .Where(a => a.EntityName == nameof(RateioContaGerencial)
                        && ((a.AfterJson != null && a.AfterJson.Contains(conta.Id.ToString()))
                            || (a.BeforeJson != null && a.BeforeJson.Contains(conta.Id.ToString()))))
            .ToListAsync();
        trilha.Count(a => a.Action == "Deleted").Should().Be(1);
        trilha.Count(a => a.Action == "Created").Should().Be(3); // o rateio original e os dois novos
        (await db.AuditTrailEntries.AsNoTracking()
            .AnyAsync(a => a.EntityName == nameof(ContaPagar) && a.EntityId == conta.Id && a.Action == "Updated"))
            .Should().BeTrue();
    }

    [Fact]
    public async Task ContaLiquidada_EdicaoComumComValorNovo_ContinuaRecusada_ESomaErradaTambem()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        var conta = await client.CriarContaPagarAsync(ApiTestClient.NovaContaPagar(
            fixture, 100m, new DateOnly(2027, 5, 2), new DateOnly(2027, 5, 10), "Conta liquidada valor"));
        await LiquidarAsync(client, conta.Id, fixture.ContaBancariaId, 100m);

        var edicao = await client.PutAsJsonAsync($"/api/v1/contas-pagar/{conta.Id}", new AtualizarContaPagarRequest(
            conta.Id, null, conta.DataEmissao, conta.PagadorId, conta.RecebedorId, conta.DataVencimento,
            conta.FormaPagamentoId, null, null, null, 150m, 0m, 0m, 0m, 1, conta.Descricao, null,
            [new RateioRequest(fixture.ContaGerencialAdministrativaId, 150m)], null), ApiTestClient.Json);
        edicao.IsSuccessStatusCode.Should().BeFalse();

        var somaErrada = await client.PutAsJsonAsync($"/api/v1/contas-pagar/{conta.Id}/categoria",
            new AlterarCategoriaLancamentoRequest([new RateioRequest(fixture.ContaGerencialAdministrativaId, 90m)]), ApiTestClient.Json);
        somaErrada.IsSuccessStatusCode.Should().BeFalse();
        (await somaErrada.Content.ReadAsStringAsync()).Should().Contain("soma dos rateios");

        var receita = await client.PutAsJsonAsync($"/api/v1/contas-pagar/{conta.Id}/categoria",
            new AlterarCategoriaLancamentoRequest([new RateioRequest(fixture.ContaGerencialReceitaId, 100m)]), ApiTestClient.Json);
        receita.IsSuccessStatusCode.Should().BeFalse();

        var vazio = await client.PutAsJsonAsync($"/api/v1/contas-pagar/{conta.Id}/categoria",
            new AlterarCategoriaLancamentoRequest([]), ApiTestClient.Json);
        vazio.IsSuccessStatusCode.Should().BeFalse();

        (await client.PutAsJsonAsync($"/api/v1/contas-pagar/{Guid.NewGuid()}/categoria",
            new AlterarCategoriaLancamentoRequest([new RateioRequest(fixture.ContaGerencialAdministrativaId, 1m)]), ApiTestClient.Json))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);

        using var scope = factory.Services.CreateWorkspaceScope();
        var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
        (await db.ContasPagar.AsNoTracking().SingleAsync(x => x.Id == conta.Id)).ValorLiquido.Should().Be(100m);
        (await db.RateiosContaGerencial.AsNoTracking().Where(r => r.ContaPagarId == conta.Id).Select(r => r.ContaGerencialId).ToListAsync())
            .Should().Equal(fixture.ContaGerencialDespesaId);
    }

    [Fact]
    public async Task ItemDeFaturaLiquidada_TrocaDeCategoria_DeveGravar_EEdicaoComumContinuaBloqueada()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        using (var scope = factory.Services.CreateWorkspaceScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
            var cartao = await db.Cartoes.SingleAsync(c => c.Id == fixture.CartaoId);
            cartao.Atualizar(cartao.Nome, cartao.Bandeira, cartao.NumeroFinal, 29, 10,
                fixture.ContaBancariaId, 5000m, true,
                recebedorPadraoFaturaId: fixture.RecebedorId,
                formaPagamentoPadraoFaturaId: fixture.FormaPagamentoManualId);
            await db.SaveChangesAsync(CancellationToken.None);
        }

        var compraId = await client.CriarCompraCartaoAsync(fixture, new DateOnly(2027, 1, 5), new DateOnly(2027, 2, 10),
            80m, "Compra fatura paga", fixture.PagadorId);
        var faturas = await client.GetFromJsonAsync<FaturaListResponse>("/api/v1/faturas?pageSize=50");
        var faturaId = faturas!.Items.Single(x => x.Competencia == "2027-01").Id;
        (await client.PostAsync($"/api/v1/faturas/{faturaId}/fechar", null)).EnsureSuccessStatusCode();
        Guid contaFaturaId;
        using (var scope = factory.Services.CreateWorkspaceScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
            contaFaturaId = await db.ContasPagar.Where(x => x.FaturaCartaoId == faturaId && !x.CartaoId.HasValue)
                .Select(x => x.Id).SingleAsync();
        }
        await LiquidarAsync(client, contaFaturaId, fixture.ContaBancariaId, 80m);

        var detalhe = await (await client.PutAsJsonAsync($"/api/v1/contas-pagar/{compraId}/categoria",
            new AlterarCategoriaLancamentoRequest([new RateioRequest(fixture.ContaGerencialAdministrativaId, 80m)]), ApiTestClient.Json))
            .LerAsync<ContaPagarDetalheResponse>();
        detalhe.Rateios.Should().ContainSingle().Which.ContaGerencialId.Should().Be(fixture.ContaGerencialAdministrativaId);
        detalhe.ValorLiquido.Should().Be(80m);

        // A conta da fatura não tem categoria.
        (await client.PutAsJsonAsync($"/api/v1/contas-pagar/{contaFaturaId}/categoria",
            new AlterarCategoriaLancamentoRequest([new RateioRequest(fixture.ContaGerencialAdministrativaId, 80m)]), ApiTestClient.Json))
            .IsSuccessStatusCode.Should().BeFalse();

        var edicao = await client.PutAsJsonAsync($"/api/v1/contas-pagar/{compraId}", new AtualizarContaPagarRequest(
            compraId, null, detalhe.DataEmissao, detalhe.PagadorId, detalhe.RecebedorId, detalhe.DataVencimento,
            detalhe.FormaPagamentoId, detalhe.CartaoId, null, null, 80m, 0m, 0m, 0m, 1, "Outra descrição", null,
            [new RateioRequest(fixture.ContaGerencialAdministrativaId, 80m)], null), ApiTestClient.Json);
        edicao.IsSuccessStatusCode.Should().BeFalse();
    }

    [Fact]
    public async Task ContaReceberEmMesFechado_TrocaDeCategoria_DeveGravar()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        Guid outraReceita;
        using (var scope = factory.Services.CreateWorkspaceScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
            outraReceita = await db.ContasGerenciais.Where(c => c.Tipo == Domain.Cadastros.ContasGerenciais.TipoContaGerencial.Receita
                    && c.Id != fixture.ContaGerencialReceitaId && c.ContaPaiId != null)
                .Select(c => c.Id).FirstOrDefaultAsync();
        }

        var criar = await client.PostAsJsonAsync("/api/v1/contas-receber", new
        {
            dataEmissao = "2020-06-01",
            dataVencimento = "2020-06-10",
            recebedorId = fixture.PagadorId,
            pagadorId = fixture.RecebedorId,
            formaPagamentoId = fixture.FormaPagamentoManualId,
            valorOriginal = 200m,
            quantidadeParcelas = 1,
            descricao = "Receita mes fechado",
            rateios = new[] { new { contaGerencialId = fixture.ContaGerencialReceitaId, valor = 200m } }
        });
        var conta = await criar.LerAsync<ContaReceberDetalheResponse>();
        var receber = await client.PostAsJsonAsync($"/api/v1/contas-receber/{conta.Id}/liquidar", new
        {
            dataLiquidacao = "2020-06-10",
            contaBancariaId = fixture.ContaBancariaId,
            valorLiquidacao = 200m
        });
        receber.StatusCode.Should().Be(HttpStatusCode.OK, await receber.Content.ReadAsStringAsync());
        var fechar = await client.PostAsync("/api/v1/fechamentos/2020-06/fechar", null);
        fechar.StatusCode.Should().Be(HttpStatusCode.OK, await fechar.Content.ReadAsStringAsync());

        var destino = outraReceita == Guid.Empty ? fixture.ContaGerencialReceitaId : outraReceita;
        var detalhe = await (await client.PutAsJsonAsync($"/api/v1/contas-receber/{conta.Id}/categoria",
            new AlterarCategoriaLancamentoRequest(
            [
                new RateioRequest(destino, 150m),
                new RateioRequest(fixture.ContaGerencialReceitaId, 50m)
            ]), ApiTestClient.Json)).LerAsync<ContaReceberDetalheResponse>();
        detalhe.Rateios.Sum(r => r.Valor).Should().Be(200m);
        detalhe.Rateios.Should().HaveCount(2);

        (await client.PutAsJsonAsync($"/api/v1/contas-receber/{conta.Id}/categoria",
            new AlterarCategoriaLancamentoRequest([new RateioRequest(fixture.ContaGerencialDespesaId, 200m)]), ApiTestClient.Json))
            .IsSuccessStatusCode.Should().BeFalse();
        (await client.PutAsJsonAsync($"/api/v1/contas-receber/{Guid.NewGuid()}/categoria",
            new AlterarCategoriaLancamentoRequest([new RateioRequest(fixture.ContaGerencialReceitaId, 1m)]), ApiTestClient.Json))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    private static async Task LiquidarAsync(HttpClient client, Guid id, Guid contaBancariaId, decimal valor)
    {
        var resposta = await client.PostAsJsonAsync($"/api/v1/contas-pagar/{id}/liquidar", new
        {
            dataLiquidacao = "2027-05-10",
            contaBancariaId,
            valorLiquidacao = valor
        });
        resposta.StatusCode.Should().Be(HttpStatusCode.OK, await resposta.Content.ReadAsStringAsync());
    }

    private sealed record FaturaListResponse(List<FaturaItem> Items);
    private sealed record FaturaItem(Guid Id, string Competencia);
}
