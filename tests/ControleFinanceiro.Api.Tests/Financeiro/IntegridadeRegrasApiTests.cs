using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Domain.Financeiro;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ControleFinanceiro.Api.Tests.Financeiro;

/// <summary>Regras financeiras da seção de integridade do code review (INT-28 a INT-33).</summary>
public sealed class IntegridadeRegrasApiTests(CustomWebApplicationFactory factory)
    : IClassFixture<CustomWebApplicationFactory>
{
    private sealed record ContaResumo(Guid Id, string StatusCodigo, decimal ValorLiquido, string Descricao, DateOnly DataEmissao);
    private sealed record ContaLista(List<ContaListaItem> Items);
    private sealed record ContaListaItem(Guid Id, int NumeroParcela, decimal ValorLiquido, string Descricao, string StatusCodigo);

    private static object NovaConta(FinancialFixtureSeed.FixtureIds fixture, decimal valor, string vencimento, string descricao,
        int parcelas = 1, Guid? cartaoId = null, decimal desconto = 0m, Guid[]? pagadores = null) => new
    {
        // Compra no cartão antes do fechamento (dia 10) cai na fatura que vence no mesmo mês.
        dataEmissao = cartaoId.HasValue ? vencimento[..8] + "05" : vencimento,
        recebedorId = fixture.RecebedorId,
        dataVencimento = vencimento,
        formaPagamentoId = cartaoId.HasValue ? fixture.FormaPagamentoCartaoId : fixture.FormaPagamentoManualId,
        cartaoId,
        valorOriginal = valor,
        valorDesconto = desconto,
        valorJuros = 0m,
        valorMulta = 0m,
        quantidadeParcelas = parcelas,
        descricao,
        rateios = new[] { new { contaGerencialId = fixture.ContaGerencialDespesaId, valor = valor - desconto } },
        pagadoresAdicionaisIds = pagadores
    };

    private static async Task<Guid> CriarAsync(HttpClient client, object request)
    {
        var response = await client.PostAsJsonAsync("/api/v1/contas-pagar", request);
        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private static Task<HttpResponseMessage> LiquidarAsync(HttpClient client, FinancialFixtureSeed.FixtureIds fixture, Guid id, decimal valor) =>
        client.PostAsJsonAsync($"/api/v1/contas-pagar/{id}/liquidar", new
        {
            dataLiquidacao = "2026-04-08",
            contaBancariaId = fixture.ContaBancariaId,
            valorLiquidacao = valor,
            atualizarValorConta = false,
            cancelarValorRestante = false
        });

    private static object Edicao(FinancialFixtureSeed.FixtureIds fixture, decimal valor, string vencimento, string descricao,
        Guid? cartaoId = null, int parcelas = 1) => new
    {
        dataEmissao = vencimento,
        recebedorId = fixture.RecebedorId,
        dataVencimento = vencimento,
        formaPagamentoId = cartaoId.HasValue ? fixture.FormaPagamentoCartaoId : fixture.FormaPagamentoManualId,
        cartaoId,
        valorOriginal = valor,
        valorDesconto = 0m,
        valorJuros = 0m,
        valorMulta = 0m,
        quantidadeParcelas = parcelas,
        descricao,
        rateios = new[] { new { contaGerencialId = fixture.ContaGerencialDespesaId, valor } }
    };

    // INT-32
    [Fact]
    public async Task PagamentoParcial_ValorAcimaDoSaldoRestante_Retorna400()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        var id = await CriarAsync(client, NovaConta(fixture, 100m, "2026-04-25", "Conta saldo"));

        (await LiquidarAsync(client, fixture, id, 50m)).StatusCode.Should().Be(HttpStatusCode.OK);
        var excedente = await LiquidarAsync(client, fixture, id, 80m);

        excedente.StatusCode.Should().Be(HttpStatusCode.BadRequest, await excedente.Content.ReadAsStringAsync());
        (await LiquidarAsync(client, fixture, id, 50m)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    // INT-33
    [Fact]
    public async Task EditarContaParcial_MantemStatusParcial()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        var id = await CriarAsync(client, NovaConta(fixture, 100m, "2026-04-25", "Conta parcial"));
        (await LiquidarAsync(client, fixture, id, 60m)).StatusCode.Should().Be(HttpStatusCode.OK);

        var editar = await client.PutAsJsonAsync($"/api/v1/contas-pagar/{id}", Edicao(fixture, 100m, "2026-04-25", "Conta parcial editada"));
        editar.StatusCode.Should().Be(HttpStatusCode.OK, await editar.Content.ReadAsStringAsync());

        var conta = await client.GetFromJsonAsync<ContaResumo>($"/api/v1/contas-pagar/{id}");
        conta!.StatusCodigo.Should().Be("PARCIAL");
        conta.Descricao.Should().Be("Conta parcial editada");
    }

    // INT-31
    [Fact]
    public async Task EditarPrimeiraParcela_NaoSobrescreveDescricaoEValorDasOutras()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        await CriarAsync(client, NovaConta(fixture, 300m, "2026-04-25", "Parcelada", parcelas: 3));
        var antes = (await client.GetFromJsonAsync<ContaLista>("/api/v1/contas-pagar?descricao=Parcelada&pageSize=10"))!
            .Items.OrderBy(x => x.NumeroParcela).ToList();
        antes.Should().HaveCount(3);

        var editar = await client.PutAsJsonAsync($"/api/v1/contas-pagar/{antes[0].Id}",
            Edicao(fixture, 120m, "2026-04-25", "Parcelada - primeira", parcelas: 3));
        editar.StatusCode.Should().Be(HttpStatusCode.OK, await editar.Content.ReadAsStringAsync());

        var depois = new List<ContaResumo>();
        foreach (var parcela in antes.Skip(1))
            depois.Add((await client.GetFromJsonAsync<ContaResumo>($"/api/v1/contas-pagar/{parcela.Id}"))!);
        depois.Select(x => x.ValorLiquido).Should().Equal(antes.Skip(1).Select(x => x.ValorLiquido));
        depois.Select(x => x.Descricao).Should().Equal(antes.Skip(1).Select(x => x.Descricao));
    }

    // INT-28
    [Fact]
    public async Task ContaDaFatura_NaoAceitaPagamentoParcialNemEdicaoDireta()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        await ConfigurarCartaoComPagamentoPadraoAsync(fixture);
        await CriarAsync(client, NovaConta(fixture, 200m, "2026-04-20", "Compra no cartão", cartaoId: fixture.CartaoId));
        var (faturaId, contaFaturaId) = await FecharFaturaAsync(client);

        var parcial = await LiquidarAsync(client, fixture, contaFaturaId, 50m);
        parcial.StatusCode.Should().Be(HttpStatusCode.BadRequest, await parcial.Content.ReadAsStringAsync());

        var editar = await client.PutAsJsonAsync($"/api/v1/contas-pagar/{contaFaturaId}", Edicao(fixture, 10m, "2026-04-20", "Fatura"));
        editar.StatusCode.Should().Be(HttpStatusCode.BadRequest, await editar.Content.ReadAsStringAsync());

        (await client.PostAsync($"/api/v1/contas-pagar/{contaFaturaId}/cancelar", null)).StatusCode
            .Should().Be(HttpStatusCode.BadRequest);

        using var scope = factory.Services.CreateWorkspaceScope();
        var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
        (await db.ContasPagar.SingleAsync(x => x.Id == contaFaturaId)).ValorLiquido.Should().Be(200m);
        (await db.FaturasCartao.SingleAsync(x => x.Id == faturaId)).ValorTotal.Should().Be(200m);
    }

    // INT-28: compra cancelada depois do fechamento atualiza a conta da fatura ainda não paga.
    [Fact]
    public async Task CompraCanceladaNaFaturaFechada_AtualizaContaDaFatura()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        await ConfigurarCartaoComPagamentoPadraoAsync(fixture);
        await CriarAsync(client, NovaConta(fixture, 200m, "2026-04-20", "Compra no cartão", cartaoId: fixture.CartaoId));
        var extraId = await CriarAsync(client, NovaConta(fixture, 80m, "2026-04-20", "Compra extra", cartaoId: fixture.CartaoId));
        var (_, contaFaturaId) = await FecharFaturaAsync(client);
        (await client.GetFromJsonAsync<ContaResumo>($"/api/v1/contas-pagar/{contaFaturaId}"))!.ValorLiquido.Should().Be(280m);

        using (var scope = factory.Services.CreateWorkspaceScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
            var compra = await db.ContasPagar.SingleAsync(x => x.Id == extraId);
            compra.Cancelar(StatusConta.CanceladaId);
            await db.SaveChangesAsync(CancellationToken.None);
        }

        (await client.GetFromJsonAsync<ContaResumo>($"/api/v1/contas-pagar/{contaFaturaId}"))!.ValorLiquido.Should().Be(200m);
    }

    // INT-30
    [Fact]
    public async Task MultiplosPagadores_ComDescontoECartao_CriaContasCoerentes()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        var pagadores = new[] { fixture.PagadorId, fixture.MembroId, fixture.RecebedorId };

        await CriarAsync(client, NovaConta(fixture, 100m, "2026-04-25", "Desconto tres", desconto: 10m, pagadores: pagadores));
        var comDesconto = (await client.GetFromJsonAsync<ContaLista>("/api/v1/contas-pagar?descricao=Desconto%20tres&pageSize=10"))!.Items;
        comDesconto.Should().HaveCount(3);
        comDesconto.Sum(x => x.ValorLiquido).Should().Be(90m);

        await CriarAsync(client, NovaConta(fixture, 90m, "2026-04-20", "Cartao dividido", cartaoId: fixture.CartaoId,
            pagadores: [fixture.PagadorId, fixture.MembroId]));
        using var scope = factory.Services.CreateWorkspaceScope();
        var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
        var noCartao = await db.ContasPagar.AsNoTracking().Where(x => x.Descricao.StartsWith("Cartao dividido")).ToListAsync();
        noCartao.Should().HaveCount(2);
        noCartao.Should().OnlyContain(x => x.StatusContaId == StatusConta.EmFaturaId && x.CartaoId == fixture.CartaoId);
        noCartao.Sum(x => x.ValorLiquido).Should().Be(90m);
    }

    // INT-29
    [Fact]
    public async Task FechamentoMensal_ContaCartaoUmaVezEBloqueiaAlteracoesNoMesFechado()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        await ConfigurarCartaoComPagamentoPadraoAsync(fixture);
        await CriarAsync(client, NovaConta(fixture, 300m, "2026-04-20", "Compra no cartão", cartaoId: fixture.CartaoId));
        await FecharFaturaAsync(client);

        var diagnostico = await client.GetFromJsonAsync<JsonElement>("/api/v1/fechamentos/2026-04");
        diagnostico.GetProperty("totalDespesas").GetDecimal().Should().Be(300m);

        (await client.PostAsync("/api/v1/fechamentos/2026-09/fechar", null)).StatusCode.Should().Be(HttpStatusCode.OK);
        var bloqueada = await client.PostAsJsonAsync("/api/v1/contas-pagar", NovaConta(fixture, 50m, "2026-09-10", "Mes fechado"));
        bloqueada.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, await bloqueada.Content.ReadAsStringAsync());

        var id = await CriarAsync(client, NovaConta(fixture, 50m, "2026-10-10", "Mes aberto"));
        var mover = await client.PutAsJsonAsync($"/api/v1/contas-pagar/{id}", Edicao(fixture, 50m, "2026-09-10", "Mes aberto"));
        mover.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        (await client.PostAsJsonAsync("/api/v1/fechamentos/2026-09/reabrir", new { justificativa = "Ajuste" }))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        await CriarAsync(client, NovaConta(fixture, 50m, "2026-09-10", "Mes reaberto"));
    }

    private async Task<(Guid FaturaId, Guid ContaFaturaId)> FecharFaturaAsync(HttpClient client)
    {
        Guid faturaId;
        using (var scope = factory.Services.CreateWorkspaceScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
            faturaId = await db.FaturasCartao.Select(x => x.Id).SingleAsync();
        }

        var fechar = await client.PostAsync($"/api/v1/faturas/{faturaId}/fechar", null);
        fechar.StatusCode.Should().Be(HttpStatusCode.OK, await fechar.Content.ReadAsStringAsync());

        using var verificacao = factory.Services.CreateWorkspaceScope();
        var contexto = verificacao.ServiceProvider.GetRequiredService<IAppDbContext>();
        var contaId = await contexto.ContasPagar.Where(x => x.FaturaCartaoId == faturaId && x.CartaoId == null)
            .Select(x => x.Id).SingleAsync();
        return (faturaId, contaId);
    }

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
}
