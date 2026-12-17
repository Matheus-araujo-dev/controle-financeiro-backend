using System.Net;
using System.Net.Http.Json;
using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Contracts.Dashboard;
using ControleFinanceiro.Contracts.Financeiro.Common;
using ControleFinanceiro.Contracts.Financeiro.ContasPagar;
using ControleFinanceiro.Contracts.Financeiro.ContasReceber;
using ControleFinanceiro.Domain.Conciliacao;
using ControleFinanceiro.Domain.Financeiro;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TipoDiaRecorrencia = ControleFinanceiro.Contracts.Financeiro.Common.TipoDiaRecorrencia;
using TipoPeriodicidadeRecorrencia = ControleFinanceiro.Contracts.Financeiro.Common.TipoPeriodicidadeRecorrencia;

namespace ControleFinanceiro.Api.Tests.Financeiro;

/// <summary>
/// Conta única com participantes (modoDivisao = ContaUnica): uma conta (e suas parcelas) no
/// responsável principal, com a cota de cada participante gravada, editável e refletida no
/// dashboard por responsável.
/// </summary>
public sealed class ContaUnicaParticipantesTests(CustomWebApplicationFactory factory)
    : IClassFixture<CustomWebApplicationFactory>
{
    private static readonly DateOnly Emissao = new(2026, 4, 5);

    private static CriarContaPagarRequest ContaUnica(
        FinancialFixtureSeed.FixtureIds fixture, decimal valor, int parcelas = 1,
        IReadOnlyList<decimal>? valores = null, Guid? principal = null, RecorrenciaConfigRequest? recorrencia = null,
        ModoDivisaoConta? modo = ModoDivisaoConta.ContaUnica) =>
        ApiTestClient.NovaContaPagar(fixture, valor, Emissao, Emissao, "Conta dividida",
            pagadorId: principal ?? fixture.PagadorId, quantidadeParcelas: parcelas, recorrencia: recorrencia) with
        {
            PagadoresAdicionaisIds = [fixture.PagadorId, fixture.MembroId],
            ValoresPorPagador = valores,
            ModoDivisao = modo
        };

    [Fact]
    public async Task CriarContaPagar_ContaUnicaParcelada_UmaSerieComCotasPorParcela()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);

        var conta = await client.CriarContaPagarAsync(ContaUnica(fixture, 100.01m, parcelas: 3, principal: fixture.MembroId));

        conta.PagadorId.Should().Be(fixture.MembroId);
        conta.GrupoPagadoresId.Should().BeNull();
        conta.Participantes.Should().HaveCount(2);
        conta.Participantes.Sum(p => p.Valor).Should().Be(conta.ValorLiquido);
        conta.Participantes.Should().Contain(p => p.PessoaId == fixture.PagadorId && p.Nome == "Cliente Fase 3");

        using var scope = factory.Services.CreateWorkspaceScope();
        var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
        var contas = await db.ContasPagar.AsNoTracking().Where(c => c.Descricao.StartsWith("Conta dividida")).ToListAsync();
        contas.Should().HaveCount(3);
        contas.Should().OnlyContain(c => c.PagadorId == fixture.MembroId);
        var participantes = await db.ParticipantesConta.AsNoTracking().ToListAsync();
        participantes.Should().HaveCount(6);
        foreach (var parcela in contas)
            participantes.Where(p => p.ContaPagarId == parcela.Id).Sum(p => p.Valor).Should().Be(parcela.ValorLiquido);
        participantes.Where(p => p.PessoaId == fixture.MembroId).Sum(p => p.Valor).Should().Be(50.01m, "o centavo fica no principal");

        var lista = await client.ObterAsync<ContaPagarListResponse>("/api/v1/contas-pagar?page=1&pageSize=50");
        lista.Items.Should().OnlyContain(i => i.Participantes.Count == 2);
        var cursor = await client.GetAsync("/api/v1/contas-pagar/cursor?pageSize=10");
        cursor.StatusCode.Should().Be(HttpStatusCode.OK);
        (await cursor.Content.ReadAsStringAsync()).Should().Contain("\"participantes\":[{");
    }

    [Fact]
    public async Task CriarContaPagar_ContaUnicaComValoresERecorrencia_OcorrenciasCopiamPercentuais()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        var recorrencia = new RecorrenciaConfigRequest(TipoPeriodicidadeRecorrencia.Mensal, TipoDiaRecorrencia.DiaFixo,
            5, Emissao, Emissao.AddMonths(2), true, null);

        var conta = await client.CriarContaPagarAsync(ContaUnica(fixture, 200m, valores: [150m, 50m], recorrencia: recorrencia));

        conta.Participantes.Single(p => p.PessoaId == fixture.PagadorId).Should().BeEquivalentTo(
            new ParticipanteContaResponse(fixture.PagadorId, "Cliente Fase 3", 150m, 75m));

        using var scope = factory.Services.CreateWorkspaceScope();
        var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
        var ocorrencias = await db.ContasPagar.AsNoTracking().Where(c => c.RegraRecorrenciaId != null).ToListAsync();
        ocorrencias.Should().HaveCountGreaterThan(1);
        var cotas = await db.ParticipantesConta.AsNoTracking().ToListAsync();
        foreach (var ocorrencia in ocorrencias)
        {
            cotas.Where(p => p.ContaPagarId == ocorrencia.Id).Should().HaveCount(2);
            cotas.Single(p => p.ContaPagarId == ocorrencia.Id && p.PessoaId == fixture.MembroId).Valor.Should().Be(50m);
        }
    }

    [Fact]
    public async Task CriarContaPagar_ModoPadrao_ContinuaUmaContaPorPessoa()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);

        var conta = await client.CriarContaPagarAsync(ContaUnica(fixture, 100m, modo: null));

        conta.Participantes.Should().BeEmpty();
        conta.GrupoPagadoresId.Should().NotBeNull();
    }

    [Theory]
    [InlineData("principal")]
    [InlineData("soma")]
    public async Task CriarContaPagar_ContaUnicaInvalida_Retorna400(string caso)
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        var request = caso == "principal"
            ? ContaUnica(fixture, 100m, principal: fixture.RecebedorId)
            : ContaUnica(fixture, 100m, valores: [60m, 30m]);

        var resposta = await client.EnviarAsync("/api/v1/contas-pagar", request);

        resposta.StatusCode.Should().Be(HttpStatusCode.BadRequest, await resposta.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task AtualizarContaPagar_Participantes_SubstituiRejeitaERemove()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        var conta = await client.CriarContaPagarAsync(ContaUnica(fixture, 100m));

        var substituida = await AtualizarAsync(client, conta, fixture, 100m,
            [new ParticipanteContaRequest(fixture.MembroId, 40m), new ParticipanteContaRequest(fixture.PagadorId, 60m)]);
        substituida.Participantes.Single(p => p.PessoaId == fixture.MembroId).Valor.Should().Be(40m);

        // Só o valor muda: as cotas acompanham a proporção.
        var maior = await AtualizarAsync(client, conta, fixture, 200m, null);
        maior.Participantes.Single(p => p.PessoaId == fixture.MembroId).Valor.Should().Be(80m);
        maior.Participantes.Single(p => p.PessoaId == fixture.PagadorId).Percentual.Should().Be(60m);

        var errada = await client.PutAsJsonAsync($"/api/v1/contas-pagar/{conta.Id}",
            Edicao(conta, fixture, 200m, [new ParticipanteContaRequest(fixture.MembroId, 1m), new ParticipanteContaRequest(fixture.PagadorId, 1m)]),
            ApiTestClient.Json);
        errada.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var semPrincipal = await client.PutAsJsonAsync($"/api/v1/contas-pagar/{conta.Id}",
            Edicao(conta, fixture, 200m, [new ParticipanteContaRequest(fixture.MembroId, 100m), new ParticipanteContaRequest(fixture.RecebedorId, 100m)]),
            ApiTestClient.Json);
        semPrincipal.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var removida = await AtualizarAsync(client, conta, fixture, 200m, []);
        removida.Participantes.Should().BeEmpty();
    }

    [Fact]
    public async Task AtualizarContaPagarParcelada_Participantes_PropagaParaParcelasSeguintes()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        var conta = await client.CriarContaPagarAsync(ContaUnica(fixture, 300m, parcelas: 3));

        var request = Edicao(conta, fixture, 100m,
            [new ParticipanteContaRequest(fixture.PagadorId, 90m), new ParticipanteContaRequest(fixture.MembroId, 10m)]) with
        { QuantidadeParcelas = 3, Rateios = [new RateioRequest(fixture.ContaGerencialDespesaId, 100m)] };
        (await client.PutAsJsonAsync($"/api/v1/contas-pagar/{conta.Id}", request, ApiTestClient.Json))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        using var scope = factory.Services.CreateWorkspaceScope();
        var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
        var cotasMembro = await db.ParticipantesConta.AsNoTracking().Where(p => p.PessoaId == fixture.MembroId).ToListAsync();
        cotasMembro.Should().HaveCount(3).And.OnlyContain(p => p.Valor == 10m);
    }

    [Fact]
    public async Task ContaReceber_ContaUnica_CriaUmaContaNoRecebedorEAtualizaCotas()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        var request = new CriarContaReceberRequest(null, Emissao, fixture.RecebedorId, fixture.MembroId, Emissao,
            fixture.FormaPagamentoManualId, null, null, null, 90m, 0m, 0m, 0m, 2, "Receita dividida", null,
            [new RateioRequest(fixture.ContaGerencialReceitaId, 90m)], null,
            PagadoresAdicionaisIds: [fixture.PagadorId, fixture.MembroId], ModoDivisao: ModoDivisaoConta.ContaUnica);

        var conta = await (await client.EnviarAsync("/api/v1/contas-receber", request)).LerAsync<ContaReceberDetalheResponse>();

        conta.PagadorId.Should().Be(fixture.MembroId);
        conta.RecebedorId.Should().Be(fixture.RecebedorId);
        conta.GrupoRecebedoresId.Should().BeNull();
        conta.Participantes.Sum(p => p.Valor).Should().Be(45m);

        var lista = await client.ObterAsync<ContaReceberListResponse>("/api/v1/contas-receber?page=1&pageSize=50");
        lista.Items.Should().HaveCount(2).And.OnlyContain(i => i.Participantes.Count == 2);

        var edicao = new AtualizarContaReceberRequest(conta.Id, null, Emissao, fixture.RecebedorId, fixture.MembroId, Emissao,
            fixture.FormaPagamentoManualId, null, null, null, 45m, 0m, 0m, 0m, 2, "Receita dividida", null,
            [new RateioRequest(fixture.ContaGerencialReceitaId, 45m)], null, AtualizarParcelasFuturas: true,
            Participantes: [new ParticipanteContaRequest(fixture.MembroId, 40m), new ParticipanteContaRequest(fixture.PagadorId, 5m)]);
        var atualizada = await (await client.PutAsJsonAsync($"/api/v1/contas-receber/{conta.Id}", edicao, ApiTestClient.Json))
            .LerAsync<ContaReceberDetalheResponse>();
        atualizada.Participantes.Single(p => p.PessoaId == fixture.PagadorId).Valor.Should().Be(5m);

        using var scope = factory.Services.CreateWorkspaceScope();
        var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
        (await db.ParticipantesConta.AsNoTracking().Where(p => p.PessoaId == fixture.PagadorId).Select(p => p.Valor).ToListAsync())
            .Should().Equal(5m, 5m);
    }

    [Fact]
    public async Task ContaReceber_ContaUnicaComRecorrencia_OcorrenciasCopiamCotas()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        var recorrencia = new RecorrenciaConfigRequest(TipoPeriodicidadeRecorrencia.Mensal, TipoDiaRecorrencia.DiaFixo,
            5, Emissao, Emissao.AddMonths(2), true, null);
        var request = new CriarContaReceberRequest(null, Emissao, fixture.MembroId, fixture.MembroId, Emissao,
            fixture.FormaPagamentoManualId, null, null, null, 100m, 0m, 0m, 0m, 1, "Aluguel recebido", null,
            [new RateioRequest(fixture.ContaGerencialReceitaId, 100m)], recorrencia,
            PagadoresAdicionaisIds: [fixture.MembroId, fixture.PagadorId], ValoresPorPagador: [30m, 70m],
            ModoDivisao: ModoDivisaoConta.ContaUnica);

        var conta = await (await client.EnviarAsync("/api/v1/contas-receber", request)).LerAsync<ContaReceberDetalheResponse>();
        conta.PagadorId.Should().Be(fixture.MembroId, "o pagador informado é o principal");

        using var scope = factory.Services.CreateWorkspaceScope();
        var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
        var ocorrencias = await db.ContasReceber.AsNoTracking().Select(c => c.Id).ToListAsync();
        ocorrencias.Should().HaveCountGreaterThan(1);
        (await db.ParticipantesConta.AsNoTracking().Where(p => p.PessoaId == fixture.PagadorId).ToListAsync())
            .Should().HaveCount(ocorrencias.Count).And.OnlyContain(p => p.Valor == 70m);
    }

    [Fact]
    public async Task DashboardPorResponsavel_ContaUnica_SomaACotaDeCadaParticipante()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        await client.CriarContaPagarAsync(ContaUnica(fixture, 100m, valores: [70m, 30m]));
        await client.CriarContaPagarAsync(ApiTestClient.NovaContaPagar(fixture, 10m, Emissao, Emissao, "Simples", pagadorId: fixture.MembroId));
        var receita = new CriarContaReceberRequest(null, Emissao, fixture.PagadorId, fixture.MembroId, Emissao,
            fixture.FormaPagamentoManualId, null, null, null, 50m, 0m, 0m, 0m, 1, "Receita dividida", null,
            [new RateioRequest(fixture.ContaGerencialReceitaId, 50m)], null,
            PagadoresAdicionaisIds: [fixture.PagadorId, fixture.MembroId], ModoDivisao: ModoDivisaoConta.ContaUnica);
        (await client.EnviarAsync("/api/v1/contas-receber", receita)).StatusCode.Should().Be(HttpStatusCode.Created);

        var resumo = await client.ObterAsync<DashboardResponsavelResumoResponse>(
            "/api/v1/dashboard/responsaveis/resumo?dataInicial=2026-04-01&dias=30");

        var pagador = resumo.Itens.Single(i => i.ResponsavelId == fixture.PagadorId);
        var membro = resumo.Itens.Single(i => i.ResponsavelId == fixture.MembroId);
        pagador.TotalDespesas.Should().Be(70m);
        membro.TotalDespesas.Should().Be(40m);
        pagador.TotalReceitas.Should().Be(50m, "em contas a receber o responsável continua o recebedor");
        membro.TotalReceitas.Should().Be(0m);
        resumo.TotalDespesas.Should().Be(110m);
    }

    [Fact]
    public async Task LiquidarComAjusteDeValor_ContaUnica_RedistribuiCotas()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        var conta = await client.CriarContaPagarAsync(ContaUnica(fixture, 100m, valores: [50m, 50m]));

        var resposta = await client.EnviarAsync($"/api/v1/contas-pagar/{conta.Id}/liquidar",
            new LiquidarContaPagarRequest(120m, Emissao, fixture.ContaBancariaId, AtualizarValorConta: true));
        resposta.StatusCode.Should().Be(HttpStatusCode.OK, await resposta.Content.ReadAsStringAsync());

        var detalhe = await client.ObterAsync<ContaPagarDetalheResponse>($"/api/v1/contas-pagar/{conta.Id}");
        detalhe.ValorLiquido.Should().Be(120m);
        detalhe.Participantes.Should().OnlyContain(p => p.Valor == 60m && p.Percentual == 50m);
    }

    [Fact]
    public async Task ConciliacaoCriarItem_ContaUnica_UmaContaComCotas()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        await client.CriarCompraCartaoAsync(fixture, new DateOnly(2026, 9, 5), new DateOnly(2026, 9, 20), 3000m, "Compra grande", fixture.MembroId);

        Guid faturaId, sessionId, itemId;
        using (var scope = factory.Services.CreateWorkspaceScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
            faturaId = await db.FaturasCartao.Where(x => x.Competencia == "2026-09").Select(x => x.Id).SingleAsync();
            var item = ItemConciliacao.CriarFatura(new DateOnly(2026, 9, 1), "LOJA", 100m, "unica-item", 1, 1);
            var session = Conciliacao.CriarFatura("fatura.pdf", faturaId, "hash-unica", [item], null, 3100m);
            db.Conciliacoes.Add(session);
            await db.SaveChangesAsync(CancellationToken.None);
            sessionId = session.Id;
            itemId = item.Id;
        }

        var response = await client.PostAsJsonAsync($"/api/v1/faturas/{faturaId}/conciliacoes/{sessionId}/itens/{itemId}/criar", new
        {
            descricao = "Compra única dividida",
            recebedorId = fixture.RecebedorId,
            pagadorId = fixture.PagadorId,
            pagadoresAdicionaisIds = new[] { fixture.MembroId },
            valoresPorPagador = new[] { 60m, 40m },
            modoDivisao = "ContaUnica",
            formaPagamentoId = fixture.FormaPagamentoCartaoId,
            rateios = new[] { new { contaGerencialId = fixture.ContaGerencialDespesaId, valor = 100m } }
        });

        response.IsSuccessStatusCode.Should().BeTrue(await response.Content.ReadAsStringAsync());
        using var verificacao = factory.Services.CreateWorkspaceScope();
        var contexto = verificacao.ServiceProvider.GetRequiredService<IAppDbContext>();
        var contas = await contexto.ContasPagar.AsNoTracking().Where(x => x.Descricao.StartsWith("Compra única dividida")).ToListAsync();
        contas.Should().ContainSingle().Which.PagadorId.Should().Be(fixture.PagadorId);
        (await contexto.ParticipantesConta.AsNoTracking().Where(p => p.ContaPagarId == contas[0].Id).Select(p => p.Valor).ToListAsync())
            .Should().BeEquivalentTo([60m, 40m]);
    }

    private static AtualizarContaPagarRequest Edicao(
        ContaPagarDetalheResponse conta, FinancialFixtureSeed.FixtureIds fixture, decimal valor,
        IReadOnlyCollection<ParticipanteContaRequest>? participantes) =>
        new(conta.Id, null, conta.DataEmissao, conta.PagadorId, fixture.RecebedorId, conta.DataVencimento,
            fixture.FormaPagamentoManualId, null, null, null, valor, 0m, 0m, 0m, conta.QuantidadeParcelas, conta.Descricao, null,
            [new RateioRequest(fixture.ContaGerencialDespesaId, valor)], null, Participantes: participantes);

    private static async Task<ContaPagarDetalheResponse> AtualizarAsync(
        HttpClient client, ContaPagarDetalheResponse conta, FinancialFixtureSeed.FixtureIds fixture, decimal valor,
        IReadOnlyCollection<ParticipanteContaRequest>? participantes) =>
        await (await client.PutAsJsonAsync($"/api/v1/contas-pagar/{conta.Id}", Edicao(conta, fixture, valor, participantes), ApiTestClient.Json))
            .LerAsync<ContaPagarDetalheResponse>();
}
