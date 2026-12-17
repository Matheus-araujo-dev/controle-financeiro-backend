using System.Net;
using System.Net.Http.Json;
using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Application.Common;
using ControleFinanceiro.Application.Financeiro.Recorrencias;
using ControleFinanceiro.Contracts.Financeiro.Common;
using ControleFinanceiro.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using TipoDiaRecorrencia = ControleFinanceiro.Contracts.Financeiro.Common.TipoDiaRecorrencia;
using TipoPeriodicidadeRecorrencia = ControleFinanceiro.Contracts.Financeiro.Common.TipoPeriodicidadeRecorrencia;

namespace ControleFinanceiro.Api.Tests.Financeiro;

/// <summary>
/// Horizonte de recorrência configurável por família (R2-BE-31, etapa 2): meses à frente ou "gerar
/// todas", com teto; só o administrador altera; aumentar gera o que falta, diminuir não apaga; a
/// configuração de uma família não vale para a outra.
/// </summary>
public sealed class ConfiguracaoRecorrenciaTests : IAsyncLifetime
{
    private const string Rota = "/api/v1/recorrencias/configuracao";
    private static readonly DateOnly Hoje = DatasNegocio.Hoje;
    private static readonly DateOnly Inicio = new(Hoje.Year, Hoje.Month, 15);

    private HostVariasFamilias _host = null!;

    public async Task InitializeAsync() => _host = await HostVariasFamilias.CriarAsync();

    public async Task DisposeAsync() => await _host.DisposeAsync();

    [Fact]
    public async Task Padrao_SeisMesesSemGerarTodas()
    {
        var (maria, _) = await _host.EntrarAsync("maria");

        var config = await maria.ObterAsync<ConfiguracaoRecorrenciaResponse>(Rota);

        config.MesesAFrente.Should().Be(6);
        config.GerarTodas.Should().BeFalse();
        config.MesesPadrao.Should().Be(6);
        config.MesesMinimo.Should().Be(1);
        config.MesesMaximo.Should().Be(24);
        config.MesesTetoGerarTodas.Should().Be(60);
        config.HorizonteAte.Should().Be(FimDoMes(Hoje.AddMonths(6)));
        config.LimiteGeracaoManualAte.Should().Be(FimDoMes(Hoje.AddMonths(24)));
        config.OcorrenciasGeradas.Should().BeNull();
    }

    [Fact]
    public async Task Aumentar_GeraOQueFalta_Diminuir_NaoApaga_EOutraFamiliaNaoMuda()
    {
        var (maria, sessaoMaria) = await _host.EntrarAsync("maria");
        var (pedro, sessaoPedro) = await _host.EntrarAsync("pedro");
        var familiaMaria = sessaoMaria.Usuario.Familia.Id;
        var familiaPedro = sessaoPedro.Usuario.Familia.Id;
        await CriarContaPagarRecorrenteAsync(maria, dataFim: null);
        await CriarContaReceberRecorrenteAsync(maria);
        await CriarContaPagarRecorrenteAsync(pedro, dataFim: null);

        (await UltimoVencimentoPagarAsync(familiaMaria)).Should().Be(Inicio.AddMonths(6));
        var pedroAntes = await ContarAsync(familiaPedro);

        var aumentou = await (await maria.PutAsJsonAsync(Rota,
            new AtualizarConfiguracaoRecorrenciaRequest(12, false), ApiTestClient.Json))
            .LerAsync<ConfiguracaoRecorrenciaResponse>();

        aumentou.MesesAFrente.Should().Be(12);
        aumentou.OcorrenciasGeradas.Should().Be(12, "6 meses a mais para a conta a pagar e 6 para a conta a receber");
        aumentou.HorizonteAte.Should().Be(FimDoMes(Hoje.AddMonths(12)));
        (await UltimoVencimentoPagarAsync(familiaMaria)).Should().Be(Inicio.AddMonths(12));
        (await UltimoVencimentoReceberAsync(familiaMaria)).Should().Be(Inicio.AddMonths(12));
        (await ContarAsync(familiaPedro)).Should().Be(pedroAntes, "a configuração é por família");
        (await pedro.ObterAsync<ConfiguracaoRecorrenciaResponse>(Rota)).MesesAFrente.Should().Be(6);

        var totalAntes = await ContarAsync(familiaMaria);
        var diminuiu = await (await maria.PutAsJsonAsync(Rota,
            new AtualizarConfiguracaoRecorrenciaRequest(3, false), ApiTestClient.Json))
            .LerAsync<ConfiguracaoRecorrenciaResponse>();

        diminuiu.MesesAFrente.Should().Be(3);
        diminuiu.OcorrenciasGeradas.Should().BeNull("diminuir não gera nem apaga");
        (await ContarAsync(familiaMaria)).Should().Be(totalAntes);
        (await ContarCanceladasAsync(familiaMaria)).Should().Be(0);

        // Conta nova com o horizonte menor só vai até 3 meses.
        var nova = await CriarContaPagarRecorrenteAsync(maria, dataFim: null, descricao: "Academia");
        (await UltimoVencimentoDaRegraAsync(familiaMaria, nova)).Should().Be(Inicio.AddMonths(3));
    }

    [Fact]
    public async Task GerarTodas_VaiAteADataFimDaRegra_ESemDataFimParaNoTeto()
    {
        var (maria, sessao) = await _host.EntrarAsync("maria");
        var familia = sessao.Usuario.Familia.Id;
        var semFim = await CriarContaPagarRecorrenteAsync(maria, dataFim: null, descricao: "Sem fim");
        var comFim = await CriarContaPagarRecorrenteAsync(maria, dataFim: Inicio.AddMonths(9), descricao: "Com fim");

        var resposta = await (await maria.PutAsJsonAsync(Rota,
            new AtualizarConfiguracaoRecorrenciaRequest(6, true), ApiTestClient.Json))
            .LerAsync<ConfiguracaoRecorrenciaResponse>();

        resposta.GerarTodas.Should().BeTrue();
        resposta.HorizonteAte.Should().Be(FimDoMes(Hoje.AddMonths(60)));
        resposta.LimiteGeracaoManualAte.Should().Be(FimDoMes(Hoje.AddMonths(60)));
        (await UltimoVencimentoDaRegraAsync(familia, comFim)).Should().Be(Inicio.AddMonths(9));
        (await UltimoVencimentoDaRegraAsync(familia, semFim)).Should().Be(Inicio.AddMonths(60));
        (await ContarDaRegraAsync(familia, semFim)).Should().Be(61, "teto de 60 meses à frente mais a conta de origem");

        // A geração manual acompanha o teto do modo e continua recusando além dele.
        var alem = await maria.EnviarAsync($"/api/v1/contas-pagar/{semFim}/gerar-ocorrencias",
            new GerarOcorrenciasRecorrenciaRequest(FimDoMes(Hoje.AddMonths(61))));
        alem.StatusCode.Should().Be(HttpStatusCode.BadRequest, await alem.Content.ReadAsStringAsync());
        var dentro = await maria.EnviarAsync($"/api/v1/contas-pagar/{semFim}/gerar-ocorrencias",
            new GerarOcorrenciasRecorrenciaRequest(FimDoMes(Hoje.AddMonths(60))));
        dentro.StatusCode.Should().Be(HttpStatusCode.OK, await dentro.Content.ReadAsStringAsync());
        (await ContarDaRegraAsync(familia, semFim)).Should().Be(61);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(25)]
    [InlineData(-3)]
    public async Task MesesForaDoIntervalo_Retorna400(int meses)
    {
        var (maria, _) = await _host.EntrarAsync("maria");

        var resposta = await maria.PutAsJsonAsync(Rota,
            new AtualizarConfiguracaoRecorrenciaRequest(meses, false), ApiTestClient.Json);

        resposta.StatusCode.Should().Be(HttpStatusCode.BadRequest, await resposta.Content.ReadAsStringAsync());
        (await maria.ObterAsync<ConfiguracaoRecorrenciaResponse>(Rota)).MesesAFrente.Should().Be(6);
    }

    [Theory]
    [InlineData("Membro")]
    [InlineData("Visualizador")]
    public async Task QuemNaoAdministra_LeMasNaoAltera(string papel)
    {
        var (maria, sessao) = await _host.EntrarAsync("maria");
        var (outro, _) = await _host.EntrarNaFamiliaAsync(maria, sessao.Usuario.Familia.Id, "joao", papel);

        (await outro.ObterAsync<ConfiguracaoRecorrenciaResponse>(Rota)).MesesAFrente.Should().Be(6);
        var resposta = await outro.PutAsJsonAsync(Rota,
            new AtualizarConfiguracaoRecorrenciaRequest(12, false), ApiTestClient.Json);

        resposta.StatusCode.Should().Be(HttpStatusCode.Forbidden, await resposta.Content.ReadAsStringAsync());
        (await maria.ObterAsync<ConfiguracaoRecorrenciaResponse>(Rota)).MesesAFrente.Should().Be(6);
    }

    [Fact]
    public async Task SemLogin_Retorna401()
    {
        using var anonimo = _host.ClienteAnonimo();

        (await anonimo.GetAsync(Rota)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Worker_UsaOHorizonteDeCadaFamilia()
    {
        var (maria, sessaoMaria) = await _host.EntrarAsync("maria");
        var (pedro, sessaoPedro) = await _host.EntrarAsync("pedro");
        var regraMaria = await CriarContaPagarRecorrenteAsync(maria, dataFim: null);
        var regraPedro = await CriarContaPagarRecorrenteAsync(pedro, dataFim: null);
        // Muda direto no banco, como se a configuração tivesse sido gravada sem gerar na hora.
        using (var scope = _host.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var familia = await db.Familias.SingleAsync(f => f.Id == sessaoMaria.Usuario.Familia.Id);
            familia.ConfigurarHorizonteRecorrencia(10, false);
            await db.SaveChangesAsync();
        }

        await WorkspaceJobRunner.RunAsync<RecorrenciaAppService>(
            _host.Services.GetRequiredService<IServiceScopeFactory>(),
            (service, token) => service.GerarOcorrenciasRecorrentesNoMesAsync(Hoje, token),
            NullLogger.Instance,
            CancellationToken.None);

        (await UltimoVencimentoDaRegraAsync(sessaoMaria.Usuario.Familia.Id, regraMaria)).Should().Be(Inicio.AddMonths(10));
        (await UltimoVencimentoDaRegraAsync(sessaoPedro.Usuario.Familia.Id, regraPedro)).Should().Be(Inicio.AddMonths(6));
    }

    private static DateOnly FimDoMes(DateOnly data) =>
        new(data.Year, data.Month, DateTime.DaysInMonth(data.Year, data.Month));

    private async Task<Guid> CriarContaPagarRecorrenteAsync(HttpClient client, DateOnly? dataFim, string descricao = "Assinatura")
    {
        var fixture = await FixtureAsync(client);
        var recorrencia = new RecorrenciaConfigRequest(
            TipoPeriodicidadeRecorrencia.Mensal, TipoDiaRecorrencia.DiaFixo, 15, Inicio, dataFim, true, null);
        return (await client.CriarContaPagarAsync(ApiTestClient.NovaContaPagar(
            fixture, 100m, Inicio, Inicio, descricao, recorrencia: recorrencia))).Id;
    }

    private async Task CriarContaReceberRecorrenteAsync(HttpClient client)
    {
        var fixture = await FixtureAsync(client);
        var resposta = await client.EnviarAsync("/api/v1/contas-receber", new
        {
            dataEmissao = Inicio,
            pagadorId = fixture.PagadorId,
            recebedorId = fixture.MembroId,
            dataVencimento = Inicio,
            formaPagamentoId = fixture.FormaPagamentoManualId,
            valorOriginal = 100m,
            valorDesconto = 0m,
            valorJuros = 0m,
            valorMulta = 0m,
            quantidadeParcelas = 1,
            descricao = "Mensalidade",
            rateios = new[] { new { contaGerencialId = fixture.ContaGerencialReceitaId, valor = 100m } },
            recorrencia = new RecorrenciaConfigRequest(
                TipoPeriodicidadeRecorrencia.Mensal, TipoDiaRecorrencia.DiaFixo, 15, Inicio, null, true, null),
        });
        resposta.StatusCode.Should().Be(HttpStatusCode.Created, await resposta.Content.ReadAsStringAsync());
    }

    private readonly Dictionary<HttpClient, FinancialFixtureSeed.FixtureIds> Fixtures = [];

    private async Task<FinancialFixtureSeed.FixtureIds> FixtureAsync(HttpClient client)
    {
        if (!Fixtures.TryGetValue(client, out var fixture))
        {
            fixture = await FinancialFixtureSeed.CreateAsync(client);
            Fixtures[client] = fixture;
        }

        return fixture;
    }

    private async Task<T> NoBancoAsync<T>(Func<AppDbContext, Task<T>> consulta)
    {
        using var scope = _host.Services.CreateScope();
        return await consulta(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }

    private Task<int> ContarAsync(Guid familiaId) => NoBancoAsync(async db =>
        await db.ContasPagar.IgnoreQueryFilters().CountAsync(x => x.FamiliaId == familiaId)
        + await db.ContasReceber.IgnoreQueryFilters().CountAsync(x => x.FamiliaId == familiaId));

    private Task<int> ContarCanceladasAsync(Guid familiaId) => NoBancoAsync(db =>
        db.ContasPagar.IgnoreQueryFilters().CountAsync(x =>
            x.FamiliaId == familiaId && x.StatusContaId == ControleFinanceiro.Domain.Financeiro.StatusConta.CanceladaId));

    private Task<DateOnly> UltimoVencimentoPagarAsync(Guid familiaId) => NoBancoAsync(db =>
        db.ContasPagar.IgnoreQueryFilters().Where(x => x.FamiliaId == familiaId).MaxAsync(x => x.DataVencimento));

    private Task<DateOnly> UltimoVencimentoReceberAsync(Guid familiaId) => NoBancoAsync(db =>
        db.ContasReceber.IgnoreQueryFilters().Where(x => x.FamiliaId == familiaId).MaxAsync(x => x.DataVencimento));

    private Task<DateOnly> UltimoVencimentoDaRegraAsync(Guid familiaId, Guid contaOrigemId) => NoBancoAsync(async db =>
    {
        var regraId = await db.ContasPagar.IgnoreQueryFilters().Where(x => x.Id == contaOrigemId).Select(x => x.RegraRecorrenciaId).SingleAsync();
        return await db.ContasPagar.IgnoreQueryFilters()
            .Where(x => x.FamiliaId == familiaId && x.RegraRecorrenciaId == regraId).MaxAsync(x => x.DataVencimento);
    });

    private Task<int> ContarDaRegraAsync(Guid familiaId, Guid contaOrigemId) => NoBancoAsync(async db =>
    {
        var regraId = await db.ContasPagar.IgnoreQueryFilters().Where(x => x.Id == contaOrigemId).Select(x => x.RegraRecorrenciaId).SingleAsync();
        return await db.ContasPagar.IgnoreQueryFilters().CountAsync(x => x.FamiliaId == familiaId && x.RegraRecorrenciaId == regraId);
    });
}
