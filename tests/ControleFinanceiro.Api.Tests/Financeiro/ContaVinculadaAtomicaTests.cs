using System.Net;
using System.Net.Http.Json;
using ControleFinanceiro.Api.Configuration;
using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Domain.Financeiro;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace ControleFinanceiro.Api.Tests.Financeiro;

/// <summary>
/// ARQ-02 (frontend): cancelar com a conta vinculada e propagar a edição para ela numa só transação.
/// </summary>
public sealed class ContaVinculadaAtomicaTests(CustomWebApplicationFactory factory)
    : IClassFixture<CustomWebApplicationFactory>
{
    private static DateOnly Emissao => DatasNegocio.Hoje;
    private static DateOnly Vencimento => DatasNegocio.Hoje.AddDays(10);

    private sealed record IdResponse(Guid Id);

    private IServiceScope Scope()
    {
        var scope = factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<IAppDbContext>().DefinirFamiliaCorrente(
            scope.ServiceProvider.GetRequiredService<IOptions<AuthOptions>>().Value.DevelopmentFamiliaId);
        return scope;
    }

    private static object CorpoPagar(FinancialFixtureSeed.FixtureIds f, decimal valor, string descricao, DateOnly vencimento,
        bool propagar = false, Guid? id = null) => new
    {
        id,
        dataEmissao = Emissao,
        recebedorId = f.RecebedorId,
        dataVencimento = vencimento,
        formaPagamentoId = f.FormaPagamentoManualId,
        valorOriginal = valor,
        valorDesconto = 0m,
        valorJuros = 0m,
        valorMulta = 0m,
        quantidadeParcelas = 1,
        descricao,
        rateios = new[] { new { contaGerencialId = f.ContaGerencialDespesaId, valor } },
        propagarParaVinculada = propagar
    };

    private async Task<(HttpClient Client, FinancialFixtureSeed.FixtureIds F, Guid PagarId, Guid ReceberId)> CriarParAsync()
    {
        await factory.ResetDatabaseAsync();
        var client = factory.CreateClient();
        var f = await FinancialFixtureSeed.CreateAsync(client);

        var pagar = await client.PostAsJsonAsync("/api/v1/contas-pagar", CorpoPagar(f, 100m, "Conserto", Vencimento));
        pagar.StatusCode.Should().Be(HttpStatusCode.Created);
        var pagarId = (await pagar.Content.ReadFromJsonAsync<IdResponse>())!.Id;

        var receber = await client.PostAsJsonAsync("/api/v1/contas-receber", new
        {
            dataEmissao = Emissao,
            pagadorId = f.PagadorId,
            dataVencimento = Vencimento,
            formaPagamentoId = f.FormaPagamentoManualId,
            valorOriginal = 100m,
            quantidadeParcelas = 1,
            descricao = "Reembolso do conserto",
            rateios = new[] { new { contaGerencialId = f.ContaGerencialReceitaId, valor = 100m } },
            contaVinculadaOrigemId = pagarId
        });
        receber.StatusCode.Should().Be(HttpStatusCode.Created, await receber.Content.ReadAsStringAsync());
        var receberId = (await receber.Content.ReadFromJsonAsync<IdResponse>())!.Id;
        return (client, f, pagarId, receberId);
    }

    [Fact]
    public async Task Cancelar_ComCancelarContaVinculada_DeveCancelarAsDuas()
    {
        var (client, _, pagarId, receberId) = await CriarParAsync();
        using (client)
        {
            var resposta = await client.PostAsJsonAsync($"/api/v1/contas-pagar/{pagarId}/cancelar", new { cancelarContaVinculada = true });
            resposta.StatusCode.Should().Be(HttpStatusCode.OK, await resposta.Content.ReadAsStringAsync());

            using var scope = Scope();
            var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
            (await db.ContasPagar.AsNoTracking().SingleAsync(c => c.Id == pagarId)).StatusContaId.Should().Be(StatusConta.CanceladaId);
            (await db.ContasReceber.AsNoTracking().SingleAsync(c => c.Id == receberId)).StatusContaId.Should().Be(StatusConta.CanceladaId);
        }
    }

    [Fact]
    public async Task Cancelar_SemOpcao_DeveManterAVinculada()
    {
        var (client, _, pagarId, receberId) = await CriarParAsync();
        using (client)
        {
            var resposta = await client.PostAsJsonAsync($"/api/v1/contas-pagar/{pagarId}/cancelar", new { });
            resposta.StatusCode.Should().Be(HttpStatusCode.OK);

            using var scope = Scope();
            var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
            (await db.ContasReceber.AsNoTracking().SingleAsync(c => c.Id == receberId)).StatusContaId.Should().NotBe(StatusConta.CanceladaId);
        }
    }

    [Fact]
    public async Task Cancelar_VinculadaLiquidada_DeveDesfazerTudo()
    {
        var (client, f, pagarId, receberId) = await CriarParAsync();
        using (client)
        {
            var liquidar = await client.PostAsJsonAsync($"/api/v1/contas-receber/{receberId}/liquidar", new
            {
                valorLiquidacao = 100m,
                dataLiquidacao = Emissao,
                contaBancariaId = f.ContaBancariaId
            });
            liquidar.EnsureSuccessStatusCode();

            var resposta = await client.PostAsJsonAsync($"/api/v1/contas-pagar/{pagarId}/cancelar", new { cancelarContaVinculada = true });
            resposta.StatusCode.Should().Be(HttpStatusCode.BadRequest);

            using var scope = Scope();
            var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
            (await db.ContasPagar.AsNoTracking().SingleAsync(c => c.Id == pagarId)).StatusContaId
                .Should().NotBe(StatusConta.CanceladaId, "a falha na vinculada desfaz o cancelamento da principal");
        }
    }

    [Fact]
    public async Task Atualizar_ComPropagarParaVinculada_DeveLevarDescricaoVencimentoEValor()
    {
        var (client, f, pagarId, receberId) = await CriarParAsync();
        using (client)
        {
            var novoVencimento = Vencimento.AddDays(5);
            var resposta = await client.PutAsJsonAsync($"/api/v1/contas-pagar/{pagarId}",
                CorpoPagar(f, 150m, "Conserto do carro", novoVencimento, propagar: true, id: pagarId));
            resposta.StatusCode.Should().Be(HttpStatusCode.OK, await resposta.Content.ReadAsStringAsync());

            using var scope = Scope();
            var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
            var receber = await db.ContasReceber.AsNoTracking().SingleAsync(c => c.Id == receberId);
            receber.ValorLiquido.Should().Be(150m);
            receber.DataVencimento.Should().Be(novoVencimento);
            receber.Descricao.Should().Be("Conserto do carro");
            receber.PagadorId.Should().Be(f.PagadorId, "campos que não são propagados ficam como estavam");
            (await db.RateiosContaGerencial.AsNoTracking().Where(r => r.ContaReceberId == receberId).SumAsync(r => r.Valor)).Should().Be(150m);
        }
    }

    [Fact]
    public async Task Atualizar_PropagarSemVinculada_DeveRetornar400ESemAlterar()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var f = await FinancialFixtureSeed.CreateAsync(client);
        var criada = await client.PostAsJsonAsync("/api/v1/contas-pagar", CorpoPagar(f, 100m, "Avulsa", Vencimento));
        var id = (await criada.Content.ReadFromJsonAsync<IdResponse>())!.Id;

        var resposta = await client.PutAsJsonAsync($"/api/v1/contas-pagar/{id}",
            CorpoPagar(f, 120m, "Avulsa", Vencimento, propagar: true, id: id));
        resposta.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        using var scope = Scope();
        var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
        (await db.ContasPagar.AsNoTracking().SingleAsync(c => c.Id == id)).ValorLiquido.Should().Be(100m);
    }
}
