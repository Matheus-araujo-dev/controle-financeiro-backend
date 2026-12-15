using System.Net;
using System.Net.Http.Json;
using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Domain.Financeiro;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ControleFinanceiro.Api.Tests.Financeiro;

public sealed class ReembolsosControllerTests(CustomWebApplicationFactory factory) : IClassFixture<CustomWebApplicationFactory>
{
    private readonly CustomWebApplicationFactory _factory = factory;

    [Fact]
    public async Task CriarReembolso_UmPagadorSemParcelar_DeveCriarUmaContaReceber()
    {
        await _factory.ResetDatabaseAsync();
        using var client = _factory.CreateClient();

        var fixture = await FinancialFixtureSeed.CreateAsync(client);

        // Create conta a pagar first
        var pagarResponse = await client.PostAsJsonAsync("/api/v1/contas-pagar", new
        {
            dataEmissao = "2026-01-10",
            recebedorId = fixture.RecebedorId,
            dataVencimento = "2026-02-10",
            formaPagamentoId = fixture.FormaPagamentoManualId,
            valorOriginal = 500m,
            valorDesconto = 0m,
            valorJuros = 0m,
            valorMulta = 0m,
            quantidadeParcelas = 1,
            descricao = "Despesa com reembolso",
            rateios = new[] { new { contaGerencialId = fixture.ContaGerencialDespesaId, valor = 500m } }
        });

        pagarResponse.StatusCode.Should().Be(HttpStatusCode.Created);
        var pagar = await pagarResponse.Content.ReadFromJsonAsync<ContaDetalheResponse>();

        // Create reembolso
        var reembolsoResponse = await client.PostAsJsonAsync("/api/v1/reembolsos/contas-pagar", new
        {
            contaOrigemId = pagar!.Id,
            parcelarIgual = false,
            valorTotal = 500m,
            pagadoresIds = new[] { fixture.PagadorId },
            formaPagamentoId = fixture.FormaPagamentoManualId,
            dataVencimento = "2026-02-10",
            descricao = "Reembolso: Despesa com reembolso",
            observacao = (string?)null,
            rateios = new[] { new { contaGerencialId = fixture.ContaGerencialReceitaId, valor = 500m } }
        });

        reembolsoResponse.StatusCode.Should().Be(HttpStatusCode.Created);
        var reembolso = await reembolsoResponse.Content.ReadFromJsonAsync<ReembolsoResponse>();
        reembolso.Should().NotBeNull();
        reembolso!.ContasReceber.Should().HaveCount(1);
        reembolso.ContasReceber[0].ValorLiquido.Should().Be(500m);
    }

    [Fact]
    public async Task CriarReembolso_TresPagadoresComParcelas_DeveCriarDozeContasReceber()
    {
        await _factory.ResetDatabaseAsync();
        using var client = _factory.CreateClient();

        var fixture = await FinancialFixtureSeed.CreateAsync(client);

        // Create three pagadores
        var pagador2 = await CreatePessoaAsync(client, "Pagador 2");
        var pagador3 = await CreatePessoaAsync(client, "Pagador 3");

        // Create conta a pagar with 4 parcelas
        var pagarResponse = await client.PostAsJsonAsync("/api/v1/contas-pagar", new
        {
            dataEmissao = "2026-01-10",
            recebedorId = fixture.RecebedorId,
            dataVencimento = "2026-02-10",
            formaPagamentoId = fixture.FormaPagamentoManualId,
            valorOriginal = 1000m,
            valorDesconto = 0m,
            valorJuros = 0m,
            valorMulta = 0m,
            quantidadeParcelas = 4,
            descricao = "Servico parcelado",
            rateios = new[] { new { contaGerencialId = fixture.ContaGerencialDespesaId, valor = 1000m } }
        });

        pagarResponse.StatusCode.Should().Be(HttpStatusCode.Created);
        var pagar = await pagarResponse.Content.ReadFromJsonAsync<ContaDetalheResponse>();

        // Create reembolso: R$750, 3 pagadores, parcelar igual (4 parcelas)
        var reembolsoResponse = await client.PostAsJsonAsync("/api/v1/reembolsos/contas-pagar", new
        {
            contaOrigemId = pagar!.Id,
            parcelarIgual = true,
            valorTotal = 750m,
            pagadoresIds = new[] { fixture.PagadorId, pagador2, pagador3 },
            formaPagamentoId = fixture.FormaPagamentoManualId,
            dataVencimento = "2026-02-10",
            descricao = "Reembolso: Servico parcelado",
            observacao = (string?)null,
            rateios = new[] { new { contaGerencialId = fixture.ContaGerencialReceitaId, valor = 750m } }
        });

        reembolsoResponse.StatusCode.Should().Be(HttpStatusCode.Created);
        var reembolso = await reembolsoResponse.Content.ReadFromJsonAsync<ReembolsoResponse>();
        reembolso.Should().NotBeNull();
        // 3 pagadores × 4 parcelas = 12 contas a receber
        reembolso!.ContasReceber.Should().HaveCount(12);
        reembolso.ContasReceber.Sum(c => c.ValorLiquido).Should().BeApproximately(750m, 0.10m);
    }

    [Fact]
    public async Task CriarReembolso_ContaJaTemReembolso_DeveRetornar400()
    {
        await _factory.ResetDatabaseAsync();
        using var client = _factory.CreateClient();

        var fixture = await FinancialFixtureSeed.CreateAsync(client);

        var pagarResponse = await client.PostAsJsonAsync("/api/v1/contas-pagar", new
        {
            dataEmissao = "2026-01-10",
            recebedorId = fixture.RecebedorId,
            dataVencimento = "2026-02-10",
            formaPagamentoId = fixture.FormaPagamentoManualId,
            valorOriginal = 200m,
            valorDesconto = 0m,
            valorJuros = 0m,
            valorMulta = 0m,
            quantidadeParcelas = 1,
            descricao = "Conta duplicada",
            rateios = new[] { new { contaGerencialId = fixture.ContaGerencialDespesaId, valor = 200m } }
        });

        var pagar = await pagarResponse.Content.ReadFromJsonAsync<ContaDetalheResponse>();

        var reembolsoBody = new
        {
            contaOrigemId = pagar!.Id,
            parcelarIgual = false,
            valorTotal = 200m,
            pagadoresIds = new[] { fixture.PagadorId },
            formaPagamentoId = fixture.FormaPagamentoManualId,
            dataVencimento = "2026-02-10",
            descricao = "Reembolso",
            observacao = (string?)null,
            rateios = new[] { new { contaGerencialId = fixture.ContaGerencialReceitaId, valor = 200m } }
        };

        // First reembolso OK
        var r1 = await client.PostAsJsonAsync("/api/v1/reembolsos/contas-pagar", reembolsoBody);
        r1.StatusCode.Should().Be(HttpStatusCode.Created);

        // Second should fail
        var r2 = await client.PostAsJsonAsync("/api/v1/reembolsos/contas-pagar", reembolsoBody);
        r2.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task CriarReembolso_ApoCriar_GetContaPagarDeveExibirGrupoReembolso()
    {
        await _factory.ResetDatabaseAsync();
        using var client = _factory.CreateClient();

        var fixture = await FinancialFixtureSeed.CreateAsync(client);

        var pagarResponse = await client.PostAsJsonAsync("/api/v1/contas-pagar", new
        {
            dataEmissao = "2026-03-01",
            recebedorId = fixture.RecebedorId,
            dataVencimento = "2026-04-01",
            formaPagamentoId = fixture.FormaPagamentoManualId,
            valorOriginal = 300m,
            valorDesconto = 0m,
            valorJuros = 0m,
            valorMulta = 0m,
            quantidadeParcelas = 1,
            descricao = "Conta com grupo",
            rateios = new[] { new { contaGerencialId = fixture.ContaGerencialDespesaId, valor = 300m } }
        });

        var pagar = await pagarResponse.Content.ReadFromJsonAsync<ContaDetalheResponse>();

        await client.PostAsJsonAsync("/api/v1/reembolsos/contas-pagar", new
        {
            contaOrigemId = pagar!.Id,
            parcelarIgual = false,
            valorTotal = 300m,
            pagadoresIds = new[] { fixture.PagadorId },
            formaPagamentoId = fixture.FormaPagamentoManualId,
            dataVencimento = "2026-04-01",
            descricao = "Reembolso",
            observacao = (string?)null,
            rateios = new[] { new { contaGerencialId = fixture.ContaGerencialReceitaId, valor = 300m } }
        });

        // GET the conta pagar detail — should expose GrupoReembolso
        var detalhe = await client.GetFromJsonAsync<ContaPagarDetalheResponse>($"/api/v1/contas-pagar/{pagar.Id}");
        detalhe.Should().NotBeNull();
        detalhe!.GrupoReembolsoId.Should().NotBeNull();
        detalhe.GrupoReembolso.Should().NotBeNull();
        detalhe.GrupoReembolso!.Contas.Should().HaveCountGreaterOrEqualTo(1);
    }

    [Fact]
    public async Task ContasPagar_ComDoisResponsaveis_DeveCriarDuasContas()
    {
        await _factory.ResetDatabaseAsync();
        using var client = _factory.CreateClient();

        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        var pagador2 = await CreatePessoaAsync(client, "Pagador 2");

        var response = await client.PostAsJsonAsync("/api/v1/contas-pagar", new
        {
            dataEmissao = "2026-04-01",
            recebedorId = fixture.RecebedorId,
            dataVencimento = "2026-05-01",
            formaPagamentoId = fixture.FormaPagamentoManualId,
            valorOriginal = 200m,
            valorDesconto = 0m,
            valorJuros = 0m,
            valorMulta = 0m,
            quantidadeParcelas = 1,
            descricao = "Despesa multi pagador",
            rateios = new[] { new { contaGerencialId = fixture.ContaGerencialDespesaId, valor = 200m } },
            pagadoresAdicionaisIds = new[] { fixture.MembroId, pagador2 }
        });

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        var conta = await response.Content.ReadFromJsonAsync<ContaDetalheResponse>();

        var detalhe = await client.GetFromJsonAsync<ContaPagarDetalheResponse>($"/api/v1/contas-pagar/{conta!.Id}");
        detalhe.Should().NotBeNull();
        detalhe!.GrupoPagadoresId.Should().NotBeNull();
        detalhe.GrupoPagadores.Should().NotBeNull();
        detalhe.GrupoPagadores!.Contas.Should().HaveCount(2);

        var list = await client.GetFromJsonAsync<ContaListResponse>(
            "/api/v1/contas-pagar?search=multi+pagador");
        list!.Items.Should().HaveCountGreaterOrEqualTo(2);
        list.Items.Sum(x => x.ValorLiquido).Should().BeApproximately(200m, 0.02m);
    }

    [Fact]
    public async Task ContasReceber_ComDoisPagadores_DeveCriarDuasContas()
    {
        await _factory.ResetDatabaseAsync();
        using var client = _factory.CreateClient();

        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        var pagador2 = await CreatePessoaAsync(client, "Pagador extra");

        var response = await client.PostAsJsonAsync("/api/v1/contas-receber", new
        {
            numeroDocumento = (string?)null,
            dataEmissao = "2026-04-01",
            recebedorId = (Guid?)null,
            pagadorId = fixture.PagadorId,
            dataVencimento = "2026-05-01",
            formaPagamentoId = fixture.FormaPagamentoManualId,
            cartaoId = (Guid?)null,
            contaBancariaId = (Guid?)null,
            dataLiquidacao = (string?)null,
            valorOriginal = 300m,
            valorDesconto = 0m,
            valorJuros = 0m,
            valorMulta = 0m,
            quantidadeParcelas = 1,
            descricao = "Receita multi pagador",
            observacao = (string?)null,
            rateios = new[] { new { contaGerencialId = fixture.ContaGerencialReceitaId, valor = 300m } },
            recorrencia = (object?)null,
            pagadoresAdicionaisIds = new[] { fixture.PagadorId, pagador2 }
        });

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        var conta = await response.Content.ReadFromJsonAsync<ContaDetalheResponse>();

        var detalhe = await client.GetFromJsonAsync<ContaReceberDetalheResponse>($"/api/v1/contas-receber/{conta!.Id}");
        detalhe.Should().NotBeNull();
        detalhe!.GrupoRecebedoresId.Should().NotBeNull();
        detalhe.GrupoRecebedores.Should().NotBeNull();
        detalhe.GrupoRecebedores!.Contas.Should().HaveCount(2);

        var list = await client.GetFromJsonAsync<ContaListResponse>(
            "/api/v1/contas-receber?search=multi+pagador");
        list!.Items.Should().HaveCountGreaterOrEqualTo(2);
        list.Items.Sum(x => x.ValorLiquido).Should().BeApproximately(300m, 0.02m);
    }

    [Fact]
    public async Task CriarReembolso_DoisPagadoresEDoisRateios_PreservaProporcaoPorConta()
    {
        await _factory.ResetDatabaseAsync();
        using var client = _factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        var outroPagador = await CreatePessoaAsync(client, "Outro pagador");
        var categoriaResponse = await client.PostAsJsonAsync("/api/v1/contas-gerenciais", new
        {
            codigo = "REC2", descricao = "Outra receita", tipo = "Receita", ativo = true
        });
        categoriaResponse.EnsureSuccessStatusCode();
        var categoria = (await categoriaResponse.Content.ReadFromJsonAsync<IdPayload>())!.Id;
        var compraResponse = await client.PostAsJsonAsync("/api/v1/contas-pagar", new
        {
            dataEmissao = "2026-01-10", recebedorId = fixture.RecebedorId,
            dataVencimento = "2026-02-10", formaPagamentoId = fixture.FormaPagamentoManualId,
            valorOriginal = 100m, quantidadeParcelas = 2, descricao = "Compra rateada",
            rateios = new[] { new { contaGerencialId = fixture.ContaGerencialDespesaId, valor = 100m } }
        });
        compraResponse.EnsureSuccessStatusCode();
        var compra = (await compraResponse.Content.ReadFromJsonAsync<IdPayload>())!.Id;
        var response = await client.PostAsJsonAsync("/api/v1/reembolsos/contas-pagar", new
        {
            contaOrigemId = compra, parcelarIgual = true, valorTotal = 100m,
            pagadoresIds = new[] { fixture.PagadorId, outroPagador },
            formaPagamentoId = fixture.FormaPagamentoManualId, dataVencimento = "2026-02-10",
            descricao = "Reembolso rateado",
            rateios = new[] {
                new { contaGerencialId = fixture.ContaGerencialReceitaId, valor = 60m },
                new { contaGerencialId = categoria, valor = 40m }
            }
        });
        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        var reembolso = (await response.Content.ReadFromJsonAsync<ReembolsoResponse>())!;
        reembolso.ContasReceber.Should().HaveCount(4);
        foreach (var conta in reembolso.ContasReceber)
        {
            var detalhe = await client.GetFromJsonAsync<RateiosDetalhe>($"/api/v1/contas-receber/{conta.Id}");
            detalhe!.Rateios.Single(x => x.ContaGerencialId == fixture.ContaGerencialReceitaId).Valor.Should().Be(15m);
            detalhe.Rateios.Single(x => x.ContaGerencialId == categoria).Valor.Should().Be(10m);
        }
    }

    // ── PRD-02 ───────────────────────────────────────────────────────────────

    private static async Task<Guid> CriarDespesaParceladaAsync(HttpClient client, FinancialFixtureSeed.FixtureIds fixture, int parcelas, decimal valor)
    {
        var resp = await client.PostAsJsonAsync("/api/v1/contas-pagar", new
        {
            dataEmissao = "2026-01-10", recebedorId = fixture.RecebedorId,
            dataVencimento = "2026-02-10", formaPagamentoId = fixture.FormaPagamentoManualId,
            valorOriginal = valor, quantidadeParcelas = parcelas, descricao = "Compra para reembolso",
            rateios = new[] { new { contaGerencialId = fixture.ContaGerencialDespesaId, valor } }
        });
        resp.EnsureSuccessStatusCode();
        return (await resp.Content.ReadFromJsonAsync<IdPayload>())!.Id;
    }

    private static object CorpoReembolso(FinancialFixtureSeed.FixtureIds fixture, Guid origem, bool parcelarIgual, decimal valor) => new
    {
        contaOrigemId = origem, parcelarIgual, valorTotal = valor,
        pagadoresIds = new[] { fixture.PagadorId },
        formaPagamentoId = fixture.FormaPagamentoManualId, dataVencimento = "2026-02-10",
        descricao = "Reembolso",
        rateios = new[] { new { contaGerencialId = fixture.ContaGerencialReceitaId, valor } }
    };

    private async Task<List<(Guid Id, int Numero)>> ParcelasDoGrupoAsync(Guid contaId)
    {
        using var scope = _factory.Services.CreateWorkspaceScope();
        var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
        var grupo = await db.ContasPagar.Where(c => c.Id == contaId).Select(c => c.GrupoParcelamentoId).SingleAsync();
        return (await db.ContasPagar.Where(c => c.GrupoParcelamentoId == grupo).OrderBy(c => c.NumeroParcela)
            .Select(c => new { c.Id, c.NumeroParcela }).ToListAsync()).Select(x => (x.Id, x.NumeroParcela)).ToList();
    }

    [Fact]
    public async Task CriarReembolso_ParcelarIgualAPartirDaParcela3_SoUsaAsParcelasSeguintes()
    {
        await _factory.ResetDatabaseAsync();
        using var client = _factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        var primeira = await CriarDespesaParceladaAsync(client, fixture, 4, 400m);
        var parcelas = await ParcelasDoGrupoAsync(primeira);
        var terceira = parcelas.Single(p => p.Numero == 3).Id;

        var resp = await client.PostAsJsonAsync("/api/v1/reembolsos/contas-pagar", CorpoReembolso(fixture, terceira, true, 200m));

        resp.StatusCode.Should().Be(HttpStatusCode.Created, await resp.Content.ReadAsStringAsync());
        var reembolso = (await resp.Content.ReadFromJsonAsync<ReembolsoResponse>())!;
        reembolso.ContasReceber.Should().HaveCount(2);
        reembolso.ContasReceber.Sum(c => c.ValorLiquido).Should().Be(200m);
        using var scope = _factory.Services.CreateWorkspaceScope();
        var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
        (await db.ContasPagar.Where(c => c.GrupoReembolsoId == reembolso.GrupoReembolsoId).CountAsync()).Should().Be(2);
    }

    [Fact]
    public async Task CancelarReembolso_DeveCancelarAsContasAReceberELiberarNovoReembolso()
    {
        await _factory.ResetDatabaseAsync();
        using var client = _factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        var conta = await CriarDespesaParceladaAsync(client, fixture, 1, 300m);
        var primeiro = (await (await client.PostAsJsonAsync("/api/v1/reembolsos/contas-pagar", CorpoReembolso(fixture, conta, false, 300m)))
            .Content.ReadFromJsonAsync<ReembolsoResponse>())!;

        var cancelar = await client.PostAsync($"/api/v1/reembolsos/{primeiro.GrupoReembolsoId}/cancelar", null);

        cancelar.StatusCode.Should().Be(HttpStatusCode.OK, await cancelar.Content.ReadAsStringAsync());
        var detalhe = await client.GetFromJsonAsync<ContaPagarDetalheResponse>($"/api/v1/contas-pagar/{conta}");
        detalhe!.GrupoReembolsoId.Should().BeNull();
        using (var scope = _factory.Services.CreateWorkspaceScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
            (await db.ContasReceber.Where(c => c.GrupoReembolsoId == primeiro.GrupoReembolsoId).Select(c => c.StatusContaId).ToListAsync())
                .Should().OnlyContain(s => s == StatusConta.CanceladaId);
        }

        var novo = await client.PostAsJsonAsync("/api/v1/reembolsos/contas-pagar", CorpoReembolso(fixture, conta, false, 250m));
        novo.StatusCode.Should().Be(HttpStatusCode.Created, await novo.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task CriarReembolso_QuandoTodasAsContasDoGrupoForamCanceladas_DevePermitirNovo()
    {
        await _factory.ResetDatabaseAsync();
        using var client = _factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        var conta = await CriarDespesaParceladaAsync(client, fixture, 1, 300m);
        var primeiro = (await (await client.PostAsJsonAsync("/api/v1/reembolsos/contas-pagar", CorpoReembolso(fixture, conta, false, 300m)))
            .Content.ReadFromJsonAsync<ReembolsoResponse>())!;
        (await client.PostAsJsonAsync($"/api/v1/contas-receber/{primeiro.ContasReceber[0].Id}/cancelar", new { })).EnsureSuccessStatusCode();

        var novo = await client.PostAsJsonAsync("/api/v1/reembolsos/contas-pagar", CorpoReembolso(fixture, conta, false, 250m));

        novo.StatusCode.Should().Be(HttpStatusCode.Created, await novo.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task CancelarReembolso_Inexistente_DeveRetornar404()
    {
        await _factory.ResetDatabaseAsync();
        using var client = _factory.CreateClient();

        var resp = await client.PostAsync($"/api/v1/reembolsos/{Guid.NewGuid()}/cancelar", null);

        resp.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    // ── Reembolso a partir de conta paga e de conta a receber (paridade MCP × tela) ──

    [Fact]
    public async Task CriarReembolso_ContaPagarJaLiquidada_DeveGerarContaReceber()
    {
        await _factory.ResetDatabaseAsync();
        using var client = _factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        var conta = await CriarDespesaParceladaAsync(client, fixture, 1, 300m);

        var liquidar = await client.PostAsJsonAsync($"/api/v1/contas-pagar/{conta}/liquidar", new
        {
            dataLiquidacao = "2026-01-15", contaBancariaId = fixture.ContaBancariaId, valorLiquidacao = 300m
        });
        liquidar.StatusCode.Should().Be(HttpStatusCode.OK, await liquidar.Content.ReadAsStringAsync());

        var resp = await client.PostAsJsonAsync("/api/v1/reembolsos/contas-pagar", CorpoReembolso(fixture, conta, false, 300m));

        resp.StatusCode.Should().Be(HttpStatusCode.Created, await resp.Content.ReadAsStringAsync());
        var reembolso = (await resp.Content.ReadFromJsonAsync<ReembolsoResponse>())!;
        reembolso.ContasReceber.Should().HaveCount(1);
        reembolso.ContasReceber[0].ValorLiquido.Should().Be(300m);
    }

    private static async Task<Guid> CriarReceitaParceladaAsync(HttpClient client, FinancialFixtureSeed.FixtureIds fixture, int parcelas, decimal valor)
    {
        var resp = await client.PostAsJsonAsync("/api/v1/contas-receber", new
        {
            dataEmissao = "2026-01-10", pagadorId = fixture.PagadorId,
            dataVencimento = "2026-02-10", formaPagamentoId = fixture.FormaPagamentoManualId,
            valorOriginal = valor, quantidadeParcelas = parcelas, descricao = "Receita para reembolso",
            rateios = new[] { new { contaGerencialId = fixture.ContaGerencialReceitaId, valor } }
        });
        resp.EnsureSuccessStatusCode();
        return (await resp.Content.ReadFromJsonAsync<IdPayload>())!.Id;
    }

    private static object CorpoReembolsoReceber(FinancialFixtureSeed.FixtureIds fixture, Guid origem, bool parcelarIgual, decimal valor, params Guid[] recebedores) => new
    {
        contaOrigemId = origem, parcelarIgual, valorTotal = valor,
        recebedoresIds = recebedores.Length > 0 ? recebedores : new[] { fixture.RecebedorId },
        formaPagamentoId = fixture.FormaPagamentoManualId, dataVencimento = "2026-02-10",
        descricao = "Reembolso da receita",
        rateios = new[] { new { contaGerencialId = fixture.ContaGerencialDespesaId, valor } }
    };

    [Fact]
    public async Task CriarReembolsoContaReceber_DoisRecebedoresParcelarIgual_DeveGerarContasPagar()
    {
        await _factory.ResetDatabaseAsync();
        using var client = _factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        var outroRecebedor = await CreatePessoaAsync(client, "Recebedor 2");
        var receita = await CriarReceitaParceladaAsync(client, fixture, 2, 400m);

        var resp = await client.PostAsJsonAsync("/api/v1/reembolsos/contas-receber",
            CorpoReembolsoReceber(fixture, receita, true, 400m, fixture.RecebedorId, outroRecebedor));

        resp.StatusCode.Should().Be(HttpStatusCode.Created, await resp.Content.ReadAsStringAsync());
        var reembolso = (await resp.Content.ReadFromJsonAsync<ReembolsoReceberResponse>())!;
        // 2 recebedores × 2 parcelas = 4 contas a pagar, somando o total.
        reembolso.ContasPagar.Should().HaveCount(4);
        reembolso.ContasPagar.Sum(c => c.ValorLiquido).Should().Be(400m);

        // Detalhe da origem exibe o grupo com as contas a pagar geradas.
        var detalhe = await client.GetFromJsonAsync<ContaReceberDetalheResponse>($"/api/v1/contas-receber/{receita}");
        detalhe!.GrupoReembolsoId.Should().Be(reembolso.GrupoReembolsoId);
        detalhe.GrupoReembolso!.Contas.Should().HaveCount(4);
    }

    [Fact]
    public async Task CriarReembolsoContaReceber_JaTemReembolsoAtivo_DeveRetornar400()
    {
        await _factory.ResetDatabaseAsync();
        using var client = _factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        var receita = await CriarReceitaParceladaAsync(client, fixture, 1, 200m);
        var corpo = CorpoReembolsoReceber(fixture, receita, false, 200m);

        (await client.PostAsJsonAsync("/api/v1/reembolsos/contas-receber", corpo)).StatusCode
            .Should().Be(HttpStatusCode.Created);
        (await client.PostAsJsonAsync("/api/v1/reembolsos/contas-receber", corpo)).StatusCode
            .Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task CriarReembolsoContaReceber_RateioDeReceita_DeveRetornar400()
    {
        await _factory.ResetDatabaseAsync();
        using var client = _factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        var receita = await CriarReceitaParceladaAsync(client, fixture, 1, 200m);

        var resp = await client.PostAsJsonAsync("/api/v1/reembolsos/contas-receber", new
        {
            contaOrigemId = receita, parcelarIgual = false, valorTotal = 200m,
            recebedoresIds = new[] { fixture.RecebedorId },
            formaPagamentoId = fixture.FormaPagamentoManualId, dataVencimento = "2026-02-10",
            descricao = "Reembolso com rateio errado",
            rateios = new[] { new { contaGerencialId = fixture.ContaGerencialReceitaId, valor = 200m } }
        });

        resp.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task CancelarReembolsoContaReceber_DeveCancelarAsContasPagarELiberarNovoReembolso()
    {
        await _factory.ResetDatabaseAsync();
        using var client = _factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        var receita = await CriarReceitaParceladaAsync(client, fixture, 1, 300m);
        var primeiro = (await (await client.PostAsJsonAsync("/api/v1/reembolsos/contas-receber",
            CorpoReembolsoReceber(fixture, receita, false, 300m)))
            .Content.ReadFromJsonAsync<ReembolsoReceberResponse>())!;

        var cancelar = await client.PostAsync($"/api/v1/reembolsos/{primeiro.GrupoReembolsoId}/cancelar", null);

        cancelar.StatusCode.Should().Be(HttpStatusCode.OK, await cancelar.Content.ReadAsStringAsync());
        var detalhe = await client.GetFromJsonAsync<ContaReceberDetalheResponse>($"/api/v1/contas-receber/{receita}");
        detalhe!.GrupoReembolsoId.Should().BeNull();
        using (var scope = _factory.Services.CreateWorkspaceScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
            (await db.ContasPagar.Where(c => c.GrupoReembolsoId == primeiro.GrupoReembolsoId).Select(c => c.StatusContaId).ToListAsync())
                .Should().OnlyContain(s => s == StatusConta.CanceladaId);
        }

        var novo = await client.PostAsJsonAsync("/api/v1/reembolsos/contas-receber",
            CorpoReembolsoReceber(fixture, receita, false, 250m));
        novo.StatusCode.Should().Be(HttpStatusCode.Created, await novo.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task CancelarReembolsoContaReceber_ComContaPagarLiquidada_DeveRetornar400()
    {
        await _factory.ResetDatabaseAsync();
        using var client = _factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        var receita = await CriarReceitaParceladaAsync(client, fixture, 1, 300m);
        var reembolso = (await (await client.PostAsJsonAsync("/api/v1/reembolsos/contas-receber",
            CorpoReembolsoReceber(fixture, receita, false, 300m)))
            .Content.ReadFromJsonAsync<ReembolsoReceberResponse>())!;

        var liquidar = await client.PostAsJsonAsync($"/api/v1/contas-pagar/{reembolso.ContasPagar[0].Id}/liquidar", new
        {
            dataLiquidacao = "2026-02-10", contaBancariaId = fixture.ContaBancariaId, valorLiquidacao = 300m
        });
        liquidar.StatusCode.Should().Be(HttpStatusCode.OK, await liquidar.Content.ReadAsStringAsync());

        var cancelar = await client.PostAsync($"/api/v1/reembolsos/{reembolso.GrupoReembolsoId}/cancelar", null);
        cancelar.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }


    private sealed record RateiosDetalhe(RateioDetalhe[] Rateios);
    private sealed record RateioDetalhe(Guid ContaGerencialId, decimal Valor);

    private static async Task<Guid> CreatePessoaAsync(HttpClient client, string nome)
    {
        var r = await client.PostAsJsonAsync("/api/v1/pessoas", new { nome, tipoPessoa = "Fisica" });
        r.EnsureSuccessStatusCode();
        var payload = await r.Content.ReadFromJsonAsync<IdPayload>();
        return payload!.Id;
    }

    private sealed record ContaDetalheResponse(Guid Id, decimal ValorLiquido, int NumeroParcela, int QuantidadeParcelas);

    private sealed record ContaPagarDetalheResponse(
        Guid Id, decimal ValorLiquido, Guid? GrupoReembolsoId, Guid? GrupoPagadoresId,
        GrupoReembolsoInfo? GrupoReembolso, GrupoPagadoresInfo? GrupoPagadores);

    private sealed record ContaReceberDetalheResponse(
        Guid Id, decimal ValorLiquido, Guid? GrupoReembolsoId, Guid? GrupoRecebedoresId,
        GrupoReembolsoInfo? GrupoReembolso, GrupoPagadoresInfo? GrupoRecebedores);

    private sealed record GrupoReembolsoInfo(Guid GrupoReembolsoId, ContaVinculadaItem[] Contas);
    private sealed record GrupoPagadoresInfo(Guid GrupoPagadoresId, ContaVinculadaItem[] Contas);
    private sealed record ContaVinculadaItem(Guid Id, decimal ValorLiquido);
    private sealed record ReembolsoResponse(Guid GrupoReembolsoId, ReembolsoContaItem[] ContasReceber);
    private sealed record ReembolsoReceberResponse(Guid GrupoReembolsoId, ReembolsoContaPagarItem[] ContasPagar);
    private sealed record ReembolsoContaPagarItem(Guid Id, Guid RecebedorId, int NumeroParcela, int QuantidadeParcelas, decimal ValorLiquido, string Descricao);
    private sealed record ReembolsoContaItem(Guid Id, Guid PagadorId, int NumeroParcela, int QuantidadeParcelas, decimal ValorLiquido, string Descricao);
    private sealed record IdPayload(Guid Id);
    private sealed record ContaListResponse(ContaResumoItem[] Items);
    private sealed record ContaResumoItem(Guid Id, decimal ValorLiquido);
}
