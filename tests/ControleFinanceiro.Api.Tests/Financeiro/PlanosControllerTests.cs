using System.Net;
using System.Net.Http.Json;
using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Contracts.Financeiro.Planos;
using ControleFinanceiro.Domain.Financeiro;
using ControleFinanceiro.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ControleFinanceiro.Api.Tests.Financeiro;

public sealed class PlanosControllerTests(CustomWebApplicationFactory factory) : IClassFixture<CustomWebApplicationFactory>
{
    private readonly CustomWebApplicationFactory _factory = factory;

    private static async Task<Guid> CriarContaBancariaAsync(HttpClient client, string nome = "Caixa Plano")
    {
        return await client.CriarContaBancariaAsync(nome);
    }

    [Fact]
    public async Task Post_DeveCriarPlanoERetornarCreated()
    {
        await _factory.ResetDatabaseAsync();
        using var client = _factory.CreateClient();

        var contaId = await CriarContaBancariaAsync(client);

        var resp = await client.PostAsJsonAsync("/api/v1/planos", new
        {
            nome = "Viagem Europa",
            descricao = "Reserva mensal para viagem",
            valorMensal = 500m,
            numParcelas = 24,
            contaBancariaCaixaId = contaId
        });

        resp.StatusCode.Should().Be(HttpStatusCode.Created);
        var plano = await resp.Content.ReadFromJsonAsync<PlanoResumoResponse>();
        plano.Should().NotBeNull();
        plano!.Nome.Should().Be("Viagem Europa");
        plano.ValorMensal.Should().Be(500m);
        plano.NumParcelas.Should().Be(24);
        plano.ParcelasPagas.Should().Be(0);
        plano.Concluido.Should().BeFalse();
        plano.Cancelado.Should().BeFalse();
    }

    [Fact]
    public async Task Get_DeveListarPlanosDoTenant()
    {
        await _factory.ResetDatabaseAsync();
        using var client = _factory.CreateClient();

        var contaId = await CriarContaBancariaAsync(client);
        await client.PostAsJsonAsync("/api/v1/planos", new
        {
            nome = "Fundo Emergência",
            valorMensal = 300m,
            numParcelas = 12,
            contaBancariaCaixaId = contaId
        });

        var lista = await client.GetFromJsonAsync<PlanoListResponse>("/api/v1/planos");

        lista.Should().NotBeNull();
        lista!.Items.Should().HaveCount(1);
        lista.Items[0].Nome.Should().Be("Fundo Emergência");
    }

    [Fact]
    public async Task GetById_DeveRetornarPlanoCriado()
    {
        await _factory.ResetDatabaseAsync();
        using var client = _factory.CreateClient();

        var contaId = await CriarContaBancariaAsync(client);
        var createResp = await client.PostAsJsonAsync("/api/v1/planos", new
        {
            nome = "Reserva Carro",
            valorMensal = 800m,
            numParcelas = 36,
            contaBancariaCaixaId = contaId
        });
        var criado = await createResp.Content.ReadFromJsonAsync<PlanoResumoResponse>();

        var detail = await client.GetFromJsonAsync<PlanoResumoResponse>($"/api/v1/planos/{criado!.Id}");

        detail.Should().NotBeNull();
        detail!.Nome.Should().Be("Reserva Carro");
    }

    [Fact]
    public async Task GetById_QuandoNaoEncontrado_DeveRetornar404()
    {
        await _factory.ResetDatabaseAsync();
        using var client = _factory.CreateClient();

        var resp = await client.GetAsync($"/api/v1/planos/{Guid.NewGuid()}");

        resp.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Put_DeveAtualizarNomeEValorMensal()
    {
        await _factory.ResetDatabaseAsync();
        using var client = _factory.CreateClient();

        var contaId = await CriarContaBancariaAsync(client);
        var createResp = await client.PostAsJsonAsync("/api/v1/planos", new
        {
            nome = "Plano Original",
            valorMensal = 200m,
            numParcelas = 6,
            contaBancariaCaixaId = contaId
        });
        var criado = await createResp.Content.ReadFromJsonAsync<PlanoResumoResponse>();

        var updateResp = await client.PutAsJsonAsync($"/api/v1/planos/{criado!.Id}", new
        {
            nome = "Plano Atualizado",
            valorMensal = 400m,
            numParcelas = 6
        });

        updateResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var atualizado = await updateResp.Content.ReadFromJsonAsync<PlanoResumoResponse>();
        atualizado!.Nome.Should().Be("Plano Atualizado");
        atualizado.ValorMensal.Should().Be(400m);
    }

    [Fact]
    public async Task Post_AdiantarParcela_DeveIncrementarParcelasPagas()
    {
        await _factory.ResetDatabaseAsync();
        using var client = _factory.CreateClient();

        var contaId = await CriarContaBancariaAsync(client);
        var createResp = await client.PostAsJsonAsync("/api/v1/planos", new
        {
            nome = "Plano Adiantar",
            valorMensal = 100m,
            numParcelas = 5,
            contaBancariaCaixaId = contaId
        });
        var criado = await createResp.Content.ReadFromJsonAsync<PlanoResumoResponse>();

        var adiantarResp = await client.PostAsync($"/api/v1/planos/{criado!.Id}/adiantar-parcela", null);

        adiantarResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var plano = await adiantarResp.Content.ReadFromJsonAsync<PlanoResumoResponse>();
        plano!.ParcelasPagas.Should().Be(1);
    }

    private static async Task<(PlanoResumoResponse Plano, Guid ContaPagarId, FinancialFixtureSeed.FixtureIds Fixture)> CriarPlanoComContaEAdiantarAsync(
        HttpClient client, CustomWebApplicationFactory factory)
    {
        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        var criado = await client.EnviarAsync("/api/v1/planos", new CriarPlanoRequest(
            "Consórcio", null, 100m, 12, fixture.ContaBancariaId,
            fixture.FormaPagamentoManualId, fixture.RecebedorId, fixture.ContaGerencialDespesaId));
        criado.StatusCode.Should().Be(HttpStatusCode.Created, await criado.Content.ReadAsStringAsync());
        var plano = (await criado.Content.ReadFromJsonAsync<PlanoResumoResponse>())!;

        var adiantar = await client.PostAsync($"/api/v1/planos/{plano.Id}/adiantar-parcela", null);
        adiantar.StatusCode.Should().Be(HttpStatusCode.OK, await adiantar.Content.ReadAsStringAsync());
        plano = (await adiantar.Content.ReadFromJsonAsync<PlanoResumoResponse>())!;

        await using var scope = factory.Services.CreateWorkspaceAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var contaId = await db.ContasPagar.Where(c => c.PlanoId == plano.Id).Select(c => c.Id).SingleAsync();
        return (plano, contaId, fixture);
    }

    private static Task<HttpResponseMessage> LiquidarAsync(HttpClient client, Guid contaId, Guid contaBancariaId) =>
        client.PostAsJsonAsync($"/api/v1/contas-pagar/{contaId}/liquidar", new
        {
            dataLiquidacao = DatasNegocio.Hoje,
            contaBancariaId,
            valorLiquidacao = 100m,
            atualizarValorConta = false
        });

    [Fact]
    public async Task AdiantarParcela_ComContaAPagar_VinculaAoPlanoESoContaOAporteNoPagamento()
    {
        await _factory.ResetDatabaseAsync();
        using var client = _factory.CreateClient();
        var (plano, contaId, fixture) = await CriarPlanoComContaEAdiantarAsync(client, _factory);

        plano.ParcelasPagas.Should().Be(1);
        plano.TotalAcumulado.Should().Be(0m, "a conta gerada ainda não foi paga");

        var liquidar = await LiquidarAsync(client, contaId, fixture.ContaBancariaId);
        liquidar.StatusCode.Should().Be(HttpStatusCode.OK, await liquidar.Content.ReadAsStringAsync());
        (await client.GetFromJsonAsync<PlanoResumoResponse>($"/api/v1/planos/{plano.Id}"))!.TotalAcumulado.Should().Be(100m);

        var estornar = await client.PostAsync($"/api/v1/contas-pagar/{contaId}/estornar", null);
        estornar.StatusCode.Should().Be(HttpStatusCode.OK, await estornar.Content.ReadAsStringAsync());
        var depois = await client.GetFromJsonAsync<PlanoResumoResponse>($"/api/v1/planos/{plano.Id}");
        depois!.TotalAcumulado.Should().Be(0m);
        depois.ParcelasPagas.Should().Be(1, "a conta continua em aberto");
    }

    [Fact]
    public async Task CancelarContaDaParcela_DevolveAParcelaAoPlano()
    {
        await _factory.ResetDatabaseAsync();
        using var client = _factory.CreateClient();
        var (plano, contaId, _) = await CriarPlanoComContaEAdiantarAsync(client, _factory);

        var cancelar = await client.PostAsJsonAsync($"/api/v1/contas-pagar/{contaId}/cancelar", new { cancelarPlanejamentoRelacionado = false });

        cancelar.StatusCode.Should().Be(HttpStatusCode.OK, await cancelar.Content.ReadAsStringAsync());
        var depois = await client.GetFromJsonAsync<PlanoResumoResponse>($"/api/v1/planos/{plano.Id}");
        depois!.ParcelasPagas.Should().Be(0);
        depois.TotalAcumulado.Should().Be(0m);
    }

    [Fact]
    public async Task CancelarPlano_CancelaAsContasEmAbertoEMantemAsPagas()
    {
        await _factory.ResetDatabaseAsync();
        using var client = _factory.CreateClient();
        var (plano, contaPagaId, fixture) = await CriarPlanoComContaEAdiantarAsync(client, _factory);
        (await LiquidarAsync(client, contaPagaId, fixture.ContaBancariaId)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.PostAsync($"/api/v1/planos/{plano.Id}/adiantar-parcela", null)).StatusCode.Should().Be(HttpStatusCode.OK);

        var cancelar = await client.PostAsync($"/api/v1/planos/{plano.Id}/cancelar", null);

        cancelar.StatusCode.Should().Be(HttpStatusCode.OK, await cancelar.Content.ReadAsStringAsync());
        var depois = (await cancelar.Content.ReadFromJsonAsync<PlanoResumoResponse>())!;
        depois.Cancelado.Should().BeTrue();
        depois.ParcelasPagas.Should().Be(1, "a parcela em aberto voltou; a paga ficou");
        depois.TotalAcumulado.Should().Be(100m);

        await using var scope = _factory.Services.CreateWorkspaceAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var status = await db.ContasPagar.Where(c => c.PlanoId == plano.Id).Select(c => c.StatusContaId).ToListAsync();
        status.Should().BeEquivalentTo([StatusConta.LiquidadaId, StatusConta.CanceladaId]);
    }

    [Fact]
    public async Task EstornarPagamento_DepoisDeRetirarOAporte_Retorna422()
    {
        await _factory.ResetDatabaseAsync();
        using var client = _factory.CreateClient();
        var (plano, contaId, fixture) = await CriarPlanoComContaEAdiantarAsync(client, _factory);
        (await LiquidarAsync(client, contaId, fixture.ContaBancariaId)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.PostAsJsonAsync($"/api/v1/planos/{plano.Id}/retirar", new { valor = 100m })).StatusCode.Should().Be(HttpStatusCode.OK);

        var estornar = await client.PostAsync($"/api/v1/contas-pagar/{contaId}/estornar", null);

        estornar.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, await estornar.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Post_RetirarDinheiro_DeveIncrementarTotalRetirado()
    {
        await _factory.ResetDatabaseAsync();
        using var client = _factory.CreateClient();

        var contaId = await CriarContaBancariaAsync(client);
        var createResp = await client.PostAsJsonAsync("/api/v1/planos", new
        {
            nome = "Plano Retirada",
            valorMensal = 500m,
            numParcelas = 12,
            contaBancariaCaixaId = contaId
        });
        var criado = await createResp.Content.ReadFromJsonAsync<PlanoResumoResponse>();

        // Acumular saldo
        await client.PostAsync($"/api/v1/planos/{criado!.Id}/adiantar-parcela", null);
        await client.PostAsync($"/api/v1/planos/{criado.Id}/adiantar-parcela", null);

        var retirarResp = await client.PostAsJsonAsync($"/api/v1/planos/{criado.Id}/retirar", new { valor = 200m });

        retirarResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var plano = await retirarResp.Content.ReadFromJsonAsync<PlanoResumoResponse>();
        plano!.TotalRetirado.Should().Be(200m);
    }

    [Fact]
    public async Task Delete_DeveCancelarPlano()
    {
        await _factory.ResetDatabaseAsync();
        using var client = _factory.CreateClient();

        var contaId = await CriarContaBancariaAsync(client);
        var createResp = await client.PostAsJsonAsync("/api/v1/planos", new
        {
            nome = "Plano Cancelar",
            valorMensal = 150m,
            numParcelas = 3,
            contaBancariaCaixaId = contaId
        });
        var criado = await createResp.Content.ReadFromJsonAsync<PlanoResumoResponse>();

        var deleteResp = await client.DeleteAsync($"/api/v1/planos/{criado!.Id}");

        deleteResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var plano = await deleteResp.Content.ReadFromJsonAsync<PlanoResumoResponse>();
        plano!.Cancelado.Should().BeTrue();
    }

    [Fact]
    public async Task Delete_DeveCancelarPlano_PeloPostCancelar()
    {
        await _factory.ResetDatabaseAsync();
        using var client = _factory.CreateClient();

        var contaId = await CriarContaBancariaAsync(client);
        var createResp = await client.PostAsJsonAsync("/api/v1/planos", new
        {
            nome = "Plano Cancelar",
            valorMensal = 150m,
            numParcelas = 3,
            contaBancariaCaixaId = contaId
        });
        var criado = await createResp.Content.ReadFromJsonAsync<PlanoResumoResponse>();

        var deleteResp = await client.PostAsync($"/api/v1/planos/{criado!.Id}/cancelar", null);

        deleteResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var plano = await deleteResp.Content.ReadFromJsonAsync<PlanoResumoResponse>();
        plano!.Cancelado.Should().BeTrue();
    }

    [Fact]
    public async Task Post_QuandoDadosInvalidos_DeveRetornar400()
    {
        await _factory.ResetDatabaseAsync();
        using var client = _factory.CreateClient();

        var resp = await client.PostAsJsonAsync("/api/v1/planos", new
        {
            nome = "",
            valorMensal = -100m,
            numParcelas = 0,
            contaBancariaCaixaId = Guid.NewGuid()
        });

        resp.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }
}

internal record ContaBancariaResumoResponse(Guid Id, string Nome);
