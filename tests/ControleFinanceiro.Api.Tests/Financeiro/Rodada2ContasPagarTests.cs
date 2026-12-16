using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Contracts.Financeiro.Common;
using ControleFinanceiro.Contracts.Financeiro.ContasPagar;
using ControleFinanceiro.Domain.Financeiro;
using TipoDiaRecorrencia = ControleFinanceiro.Contracts.Financeiro.Common.TipoDiaRecorrencia;
using TipoPeriodicidadeRecorrencia = ControleFinanceiro.Contracts.Financeiro.Common.TipoPeriodicidadeRecorrencia;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ControleFinanceiro.Api.Tests.Financeiro;

/// <summary>
/// Rodada 2 do code review (R2-BE-01 a R2-BE-07): compra de cartão vinculada a fatura, edição que
/// troca/retira o cartão, liquidação parcial com "atualizar recorrência", remoção da fatura com
/// reembolso e descrição de parcela do reembolso.
/// </summary>
public sealed class Rodada2ContasPagarTests(CustomWebApplicationFactory factory)
    : IClassFixture<CustomWebApplicationFactory>
{
    private static readonly DateOnly Compra = new(2026, 4, 5);
    private static readonly DateOnly Vencimento = new(2026, 4, 20);

    // R2-BE-01: a compra de cartão vinculada a uma fatura não é a conta da fatura; liquidá-la
    // direto pagaria a fatura inteira pelo valor de um item.
    [Fact]
    public async Task LiquidarCompraDeCartaoVinculadaAFatura_Retorna400EFaturaContinuaAberta()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        var compraA = await client.CriarCompraCartaoAsync(fixture, Compra, Vencimento, 100m, "Compra A", fixture.PagadorId);
        var compraB = await client.CriarCompraCartaoAsync(fixture, Compra, Vencimento, 50m, "Compra B", fixture.PagadorId);
        var faturaId = await VincularAFaturaAsync(compraA);

        var response = await client.EnviarAsync($"/api/v1/contas-pagar/{compraA}/liquidar",
            new LiquidarContaPagarRequest(100m, Vencimento, fixture.ContaBancariaId));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, await response.Content.ReadAsStringAsync());
        using var scope = factory.Services.CreateWorkspaceScope();
        var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
        (await db.FaturasCartao.AsNoTracking().SingleAsync(x => x.Id == faturaId)).Status.Should().Be(StatusFaturaCartao.Aberta);
        (await db.ContasPagar.AsNoTracking().Where(x => x.Id == compraA || x.Id == compraB).ToListAsync())
            .Should().OnlyContain(x => x.StatusContaId == StatusConta.EmFaturaId);
        (await db.MovimentacoesFinanceiras.AsNoTracking().CountAsync()).Should().Be(0);
    }

    // R2-BE-02: retirar o cartão na edição tem de desfazer o vínculo com a fatura; senão a compra
    // passaria a ser tratada como a conta consolidada da fatura.
    [Fact]
    public async Task EditarCompraRetirandoOCartao_LimpaOVinculoComAFatura()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        var compra = await client.CriarCompraCartaoAsync(fixture, Compra, Vencimento, 100m, "Compra", fixture.PagadorId);
        await client.CriarCompraCartaoAsync(fixture, Compra, Vencimento, 50m, "Outra", fixture.PagadorId);
        var faturaId = await VincularAFaturaAsync(compra);

        var response = await client.PutAsJsonAsync($"/api/v1/contas-pagar/{compra}",
            Edicao(compra, fixture, Compra, Vencimento, 100m, "Compra", fixture.FormaPagamentoManualId, cartaoId: null),
            ApiTestClient.Json);

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        using var scope = factory.Services.CreateWorkspaceScope();
        var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
        var conta = await db.ContasPagar.AsNoTracking().SingleAsync(x => x.Id == compra);
        conta.CartaoId.Should().BeNull();
        conta.FaturaCartaoId.Should().BeNull("a conta deixou de ser compra de cartão");
        conta.EhContaDaFatura.Should().BeFalse();
        conta.StatusContaId.Should().Be(StatusConta.PendenteId);
        (await db.FaturasCartao.AsNoTracking().SingleAsync(x => x.Id == faturaId)).ValorTotal.Should().Be(50m);
    }

    // R2-BE-02: trocar o cartão sem mexer no vencimento não pode deixar a compra apontando para a
    // fatura do cartão antigo.
    [Fact]
    public async Task EditarCompraTrocandoOCartao_NaoMantemAFaturaDoCartaoAntigo()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        var outroCartao = await CriarOutroCartaoAsync(client, fixture);
        var compra = await client.CriarCompraCartaoAsync(fixture, Compra, Vencimento, 100m, "Compra", fixture.PagadorId);
        await client.CriarCompraCartaoAsync(fixture, Compra, Vencimento, 30m, "Já no outro", fixture.PagadorId, cartaoId: outroCartao);
        var faturaAntiga = await VincularAFaturaAsync(compra);

        var response = await client.PutAsJsonAsync($"/api/v1/contas-pagar/{compra}",
            Edicao(compra, fixture, Compra, Vencimento, 100m, "Compra", fixture.FormaPagamentoCartaoId, outroCartao),
            ApiTestClient.Json);

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        using var scope = factory.Services.CreateWorkspaceScope();
        var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
        var conta = await db.ContasPagar.AsNoTracking().SingleAsync(x => x.Id == compra);
        var faturaNova = await db.FaturasCartao.AsNoTracking().SingleAsync(x => x.CartaoId == outroCartao);
        conta.CartaoId.Should().Be(outroCartao);
        conta.FaturaCartaoId.Should().Be(faturaNova.Id);
        conta.FaturaCartaoId.Should().NotBe(faturaAntiga);
        faturaNova.ValorTotal.Should().Be(130m);
    }

    // R2-BE-03: a fatura de destino também é verificada. Com "forçar próxima fatura", a compra era
    // empurrada para a competência seguinte sem checar se ela também estava fechada.
    [Fact]
    public async Task EditarCompraParaFaturaDeDestinoFechada_Retorna400ECompraNaoMuda()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        await client.CriarCompraCartaoAsync(fixture, new DateOnly(2026, 3, 5), new DateOnly(2026, 3, 20), 10m, "Março", fixture.PagadorId);
        await client.CriarCompraCartaoAsync(fixture, Compra, Vencimento, 20m, "Abril", fixture.PagadorId);
        var compra = await client.CriarCompraCartaoAsync(
            fixture, new DateOnly(2026, 5, 5), new DateOnly(2026, 5, 20), 100m, "Maio", fixture.PagadorId);
        foreach (var competencia in new[] { "2026-03", "2026-04" })
        {
            (await client.PostAsync($"/api/v1/faturas/{await FaturaDaCompetenciaAsync(competencia)}/fechar", null))
                .StatusCode.Should().Be(HttpStatusCode.OK);
        }

        var response = await client.PutAsJsonAsync($"/api/v1/contas-pagar/{compra}",
            Edicao(compra, fixture, new DateOnly(2026, 3, 5), new DateOnly(2026, 3, 20), 100m, "Maio",
                fixture.FormaPagamentoCartaoId, fixture.CartaoId) with { ForcarProximaFatura = true },
            ApiTestClient.Json);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, await response.Content.ReadAsStringAsync());
        using var scope = factory.Services.CreateWorkspaceScope();
        var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
        (await db.ContasPagar.AsNoTracking().SingleAsync(x => x.Id == compra)).DataVencimento.Should().Be(new DateOnly(2026, 5, 20));
        (await db.FaturasCartao.AsNoTracking().SingleAsync(x => x.Competencia == "2026-04")).ValorTotal.Should().Be(20m);
    }

    // R2-BE-04: "alterar futuras" aplica as mesmas guardas da edição unitária.
    [Fact]
    public async Task AlterarFuturas_ComOcorrenciaEmFaturaFechada_Retorna400ENaoAlteraNada()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        var (origemId, dataCompra) = await CriarCompraRecorrenteCartaoAsync(client, fixture, dia: 5);
        Guid faturaSeguinte;
        using (var scope = factory.Services.CreateWorkspaceScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
            var competencia = dataCompra.AddMonths(1).ToString("yyyy-MM");
            faturaSeguinte = await db.FaturasCartao.Where(x => x.Competencia == competencia).Select(x => x.Id).SingleAsync();
        }

        (await client.PostAsync($"/api/v1/faturas/{faturaSeguinte}/fechar", null)).StatusCode.Should().Be(HttpStatusCode.OK);

        var response = await client.EnviarAsync($"/api/v1/contas-pagar/{origemId}/alterar-futuras",
            Edicao(origemId, fixture, dataCompra, dataCompra, 250m, "Assinatura nova",
                fixture.FormaPagamentoCartaoId, fixture.CartaoId) with { DataCompra = dataCompra });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, await response.Content.ReadAsStringAsync());
        using var verificacao = factory.Services.CreateWorkspaceScope();
        var contexto = verificacao.ServiceProvider.GetRequiredService<IAppDbContext>();
        (await contexto.ContasPagar.AsNoTracking().ToListAsync())
            .Should().OnlyContain(x => x.ValorLiquido == 100m && x.Descricao == "Assinatura cartão");
    }

    // R2-BE-04: em conta de cartão o vencimento das futuras é o da fatura de cada mês; o
    // vencimento do request (data da compra, no formulário) não pode deslocar a competência.
    [Fact]
    public async Task AlterarFuturas_CompraDeCartaoAposOFechamento_MantemUmaOcorrenciaPorFatura()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        // Dia 15 é depois do fechamento (dia 10): a compra cai na fatura do mês seguinte.
        var (origemId, dataCompra) = await CriarCompraRecorrenteCartaoAsync(client, fixture, dia: 15);
        var vencimentosAntes = await VencimentosAsync();

        var response = await client.EnviarAsync($"/api/v1/contas-pagar/{origemId}/alterar-futuras",
            Edicao(origemId, fixture, dataCompra, dataCompra, 250m, "Assinatura nova",
                fixture.FormaPagamentoCartaoId, fixture.CartaoId) with { DataCompra = dataCompra });

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        (await VencimentosAsync()).Should().Equal(vencimentosAntes);
        using var scope = factory.Services.CreateWorkspaceScope();
        var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
        var contas = await db.ContasPagar.AsNoTracking().OrderBy(x => x.DataVencimento).ToListAsync();
        contas.Should().OnlyContain(x => x.ValorLiquido == 250m);
        contas.Select(x => x.DataCompra!.Value.Month).Should().OnlyHaveUniqueItems("a data da compra acompanha o mês de cada ocorrência");
        var faturas = await db.FaturasCartao.AsNoTracking().ToListAsync();
        faturas.Should().HaveCount(contas.Count).And.OnlyContain(x => x.ValorTotal == 250m);
    }

    // R2-BE-05: pagamento parcial não é "o novo valor" da conta; a flag não pode reescrever o
    // modelo da recorrência nem as ocorrências futuras.
    [Fact]
    public async Task LiquidacaoParcialComAtualizarRecorrencia_NaoReescreveModeloNemFuturas()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        var inicio = new DateOnly(DatasNegocio.Hoje.Year, DatasNegocio.Hoje.Month, 15);
        var conta = await client.CriarContaPagarAsync(ApiTestClient.NovaContaPagar(
            fixture, 500m, inicio, inicio, "Aluguel",
            recorrencia: new RecorrenciaConfigRequest(
                TipoPeriodicidadeRecorrencia.Mensal, TipoDiaRecorrencia.DiaFixo, 15, inicio, null, true, null)));

        var response = await client.EnviarAsync($"/api/v1/contas-pagar/{conta.Id}/liquidar",
            new LiquidarContaPagarRequest(100m, inicio, fixture.ContaBancariaId, AtualizarRecorrencia: true));

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        using var scope = factory.Services.CreateWorkspaceScope();
        var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
        var contas = await db.ContasPagar.AsNoTracking().ToListAsync();
        contas.Should().HaveCountGreaterThan(1);
        contas.Should().OnlyContain(x => x.ValorLiquido == 500m);
        contas.Single(x => x.Id == conta.Id).StatusContaId.Should().Be(StatusConta.ParcialId);
        var regra = await db.RegrasRecorrencia.AsNoTracking().SingleAsync();
        JsonDocument.Parse(regra.TemplateJson).RootElement.GetProperty("ValorOriginal").GetDecimal().Should().Be(500m);
    }

    // R2-BE-05: o mesmo em contas a receber.
    [Fact]
    public async Task RecebimentoParcialComAtualizarRecorrencia_NaoReescreveModeloNemFuturas()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        var inicio = new DateOnly(DatasNegocio.Hoje.Year, DatasNegocio.Hoje.Month, 15);
        var criar = await client.PostAsJsonAsync("/api/v1/contas-receber", new
        { recebedorId = fixture.MembroId,
            dataEmissao = inicio, pagadorId = fixture.PagadorId, dataVencimento = inicio,
            formaPagamentoId = fixture.FormaPagamentoManualId, valorOriginal = 500m, quantidadeParcelas = 1,
            descricao = "Mensalidade",
            rateios = new[] { new { contaGerencialId = fixture.ContaGerencialReceitaId, valor = 500m } },
            recorrencia = new { tipoPeriodicidade = "Mensal", tipoDia = "DiaFixo", diaOrdemMensal = 15,
                dataInicio = inicio, permiteEdicaoOcorrenciaIndividual = true }
        });
        criar.StatusCode.Should().Be(HttpStatusCode.Created, await criar.Content.ReadAsStringAsync());
        var contaId = (await criar.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        var response = await client.PostAsJsonAsync($"/api/v1/contas-receber/{contaId}/liquidar", new
        {
            dataLiquidacao = inicio, contaBancariaId = fixture.ContaBancariaId, valorLiquidacao = 100m,
            atualizarRecorrencia = true
        });

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        using var scope = factory.Services.CreateWorkspaceScope();
        var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
        var contas = await db.ContasReceber.AsNoTracking().ToListAsync();
        contas.Should().HaveCountGreaterThan(1);
        contas.Should().OnlyContain(x => x.ValorLiquido == 500m);
        var regra = await db.RegrasRecorrencia.AsNoTracking().SingleAsync();
        JsonDocument.Parse(regra.TemplateJson).RootElement.GetProperty("ValorOriginal").GetDecimal().Should().Be(500m);
    }

    // R2-BE-06: reembolso com recebimento parcial tem entrada efetivada; remover a compra da
    // fatura não pode apagar a conta a receber nem a movimentação.
    [Fact]
    public async Task RemoverDaFatura_ComReembolsoParcialmenteRecebido_Retorna400EMantemRecebimento()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        var compra = await client.CriarCompraCartaoAsync(fixture, Compra, Vencimento, 100m, "Compra", fixture.PagadorId);
        var reembolso = await CriarReembolsoAsync(client, fixture, compra, 100m, parcelarIgual: false, "Reembolso");
        (await client.PostAsJsonAsync($"/api/v1/contas-receber/{reembolso[0]}/liquidar", new
        {
            dataLiquidacao = Vencimento, contaBancariaId = fixture.ContaBancariaId, valorLiquidacao = 40m
        })).StatusCode.Should().Be(HttpStatusCode.OK);

        var response = await client.DeleteAsync($"/api/v1/contas-pagar/{compra}/remover-da-fatura");

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, await response.Content.ReadAsStringAsync());
        using var scope = factory.Services.CreateWorkspaceScope();
        var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
        (await db.ContasPagar.AsNoTracking().AnyAsync(x => x.Id == compra)).Should().BeTrue();
        (await db.ContasReceber.AsNoTracking().SingleAsync(x => x.Id == reembolso[0])).StatusContaId.Should().Be(StatusConta.ParcialId);
        (await db.MovimentacoesFinanceiras.AsNoTracking().SingleAsync(x => x.ContaReceberId == reembolso[0])).Valor.Should().Be(40m);
    }

    // R2-BE-06: remover a parcela 2 em diante não apaga o reembolso da parcela 1, que continua.
    [Fact]
    public async Task RemoverDaFatura_ParcelaDoMeio_ApagaSoOsReembolsosDasParcelasRemovidas()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        var primeira = await client.CriarCompraCartaoAsync(fixture, Compra, 300m, "Notebook", quantidadeParcelas: 3);
        Guid segunda;
        using (var scope = factory.Services.CreateWorkspaceScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
            segunda = await db.ContasPagar.Where(x => x.NumeroParcela == 2).Select(x => x.Id).SingleAsync();
        }

        var reembolsos = await CriarReembolsoAsync(client, fixture, primeira.Id, 300m, parcelarIgual: true, "Reembolso notebook");
        reembolsos.Should().HaveCount(3);

        (await client.DeleteAsync($"/api/v1/contas-pagar/{segunda}/remover-da-fatura"))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);

        using var verificacao = factory.Services.CreateWorkspaceScope();
        var contexto = verificacao.ServiceProvider.GetRequiredService<IAppDbContext>();
        (await contexto.ContasPagar.AsNoTracking().Select(x => x.NumeroParcela).ToListAsync()).Should().Equal(1);
        var restantes = await contexto.ContasReceber.AsNoTracking().ToListAsync();
        restantes.Should().ContainSingle("o reembolso da parcela que ficou não é apagado")
            .Which.ContaVinculadaId.Should().Be(primeira.Id);
    }

    // R2-BE-07: só o marcador "x/N" do fim da descrição é tratado; datas no meio do texto ficam.
    [Fact]
    public async Task ReembolsoParcelado_DescricaoComDatas_NaoPerdeAsDatas()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        var conta = await client.CriarContaPagarAsync(ApiTestClient.NovaContaPagar(
            fixture, 200m, Compra, Vencimento, "Hotel", quantidadeParcelas: 2));

        await CriarReembolsoAsync(client, fixture, conta.Id, 200m, parcelarIgual: true, "Hotel 10/12 a 15/12");

        using var scope = factory.Services.CreateWorkspaceScope();
        var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
        (await db.ContasReceber.AsNoTracking().OrderBy(x => x.NumeroParcela).Select(x => x.Descricao).ToListAsync())
            .Should().Equal("Hotel 10/12 a 15/12 1/2", "Hotel 10/12 a 15/12 2/2");
    }

    private static AtualizarContaPagarRequest Edicao(
        Guid id, FinancialFixtureSeed.FixtureIds fixture, DateOnly dataEmissao, DateOnly dataVencimento, decimal valor,
        string descricao, Guid formaPagamentoId, Guid? cartaoId) =>
        new(id, null, dataEmissao, fixture.PagadorId, fixture.RecebedorId, dataVencimento, formaPagamentoId, cartaoId,
            null, null, valor, 0m, 0m, 0m, 1, descricao, null,
            [new RateioRequest(fixture.ContaGerencialDespesaId, valor)], null);

    /// <summary>Vincula a compra à fatura do mês, como fazem a conciliação e a criação de item pela fatura.</summary>
    private async Task<Guid> VincularAFaturaAsync(Guid contaId)
    {
        using var scope = factory.Services.CreateWorkspaceScope();
        var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
        var conta = await db.ContasPagar.SingleAsync(x => x.Id == contaId);
        var faturaId = await db.FaturasCartao.Where(x => x.CartaoId == conta.CartaoId).Select(x => x.Id).SingleAsync();
        conta.VincularFaturaCartao(faturaId);
        await db.SaveChangesAsync(CancellationToken.None);
        return faturaId;
    }

    private async Task<Guid> FaturaDaCompetenciaAsync(string competencia)
    {
        using var scope = factory.Services.CreateWorkspaceScope();
        var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
        return await db.FaturasCartao.Where(x => x.Competencia == competencia).Select(x => x.Id).SingleAsync();
    }

    private async Task<List<DateOnly>> VencimentosAsync()
    {
        using var scope = factory.Services.CreateWorkspaceScope();
        var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
        return await db.ContasPagar.AsNoTracking().OrderBy(x => x.DataVencimento).Select(x => x.DataVencimento).ToListAsync();
    }

    private static async Task<Guid> CriarOutroCartaoAsync(HttpClient client, FinancialFixtureSeed.FixtureIds fixture)
    {
        var response = await client.PostAsJsonAsync("/api/v1/cartoes", new
        {
            nome = "Outro cartão", bandeira = "Master", numeroFinal = "9999",
            diaFechamentoFatura = 10, diaVencimentoFatura = 20,
            contaBancariaPagamentoPadraoId = fixture.ContaBancariaId, limiteCredito = 3000m, ativo = true
        });
        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private static async Task<(Guid Id, DateOnly DataCompra)> CriarCompraRecorrenteCartaoAsync(
        HttpClient client, FinancialFixtureSeed.FixtureIds fixture, int dia)
    {
        var data = new DateOnly(DatasNegocio.Hoje.Year, DatasNegocio.Hoje.Month, dia);
        var request = ApiTestClient.NovaContaPagar(
            fixture, 100m, data, data, "Assinatura cartão",
            formaPagamentoId: fixture.FormaPagamentoCartaoId, cartaoId: fixture.CartaoId, pagadorId: fixture.PagadorId,
            recorrencia: new RecorrenciaConfigRequest(
                TipoPeriodicidadeRecorrencia.Mensal, TipoDiaRecorrencia.DiaFixo, dia, data, null, true, null))
            with { DataCompra = data };
        return ((await client.CriarContaPagarAsync(request)).Id, data);
    }

    private static async Task<List<Guid>> CriarReembolsoAsync(
        HttpClient client, FinancialFixtureSeed.FixtureIds fixture, Guid contaOrigemId, decimal valor, bool parcelarIgual,
        string descricao)
    {
        var response = await client.PostAsJsonAsync("/api/v1/reembolsos/contas-pagar", new
        {
            contaOrigemId, parcelarIgual, valorTotal = valor,
            pagadoresIds = new[] { fixture.PagadorId },
            formaPagamentoId = fixture.FormaPagamentoManualId,
            dataVencimento = Vencimento, descricao, observacao = (string?)null,
            rateios = new[] { new { contaGerencialId = fixture.ContaGerencialReceitaId, valor } }
        });
        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        var corpo = await response.Content.ReadFromJsonAsync<JsonElement>();
        return corpo.GetProperty("contasReceber").EnumerateArray().Select(x => x.GetProperty("id").GetGuid()).ToList();
    }
}
