using System.Net;
using System.Net.Http.Json;
using ControleFinanceiro.Api.Configuration;
using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Application.Common;
using ControleFinanceiro.Application.Financeiro.Recorrencias;
using ControleFinanceiro.Contracts.Cadastros.ContasBancarias;
using ControleFinanceiro.Contracts.Financeiro.Common;
using ControleFinanceiro.Contracts.Financeiro.Transferencias;
using ControleFinanceiro.Domain.Anexos;
using ControleFinanceiro.Domain.Common;
using ControleFinanceiro.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TipoDiaRecorrencia = ControleFinanceiro.Contracts.Financeiro.Common.TipoDiaRecorrencia;
using TipoPeriodicidadeRecorrencia = ControleFinanceiro.Contracts.Financeiro.Common.TipoPeriodicidadeRecorrencia;

namespace ControleFinanceiro.Api.Tests.Financeiro;

/// <summary>
/// Rodada 2 do code review: validações de tamanho e de enum (R2-BE-09, 26), teto da geração manual
/// de recorrência (R2-BE-31), regra encerrada (R2-BE-33), transferência com conta inativa
/// (R2-BE-42), limpeza periódica (R2-BE-13, 35) e saldo da conta bancária (R2-BE-23).
/// </summary>
public sealed class Rodada2DiversosTests(CustomWebApplicationFactory factory)
    : IClassFixture<CustomWebApplicationFactory>
{
    private static readonly DateOnly Hoje = DatasNegocio.Hoje;

    [Fact]
    public async Task Transferencia_DescricaoAcimaDoLimite_Retorna400EmVezDe500()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        var destino = await client.CriarContaBancariaAsync("Reserva");

        var resposta = await client.EnviarAsync("/api/v1/transferencias",
            new CriarTransferenciaRequest(fixture.ContaBancariaId, destino, 10m, Hoje, new string('x', 501)));

        resposta.StatusCode.Should().Be(HttpStatusCode.BadRequest, await resposta.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Transferencia_ParaContaInativa_Retorna400()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        var destino = await client.CriarContaBancariaAsync("Conta encerrada");
        (await client.PutAsJsonAsync($"/api/v1/contas-bancarias/{destino}", new AtualizarContaBancariaRequest(
            "Conta encerrada", "Banco Teste", null, null, null, 0m, new DateOnly(2026, 1, 1), null, Ativo: false),
            ApiTestClient.Json)).EnsureSuccessStatusCode();

        var paraInativa = await client.EnviarAsync("/api/v1/transferencias",
            new CriarTransferenciaRequest(fixture.ContaBancariaId, destino, 10m, Hoje, null));
        var deInativa = await client.EnviarAsync("/api/v1/transferencias",
            new CriarTransferenciaRequest(destino, fixture.ContaBancariaId, 10m, Hoje, null));

        paraInativa.StatusCode.Should().Be(HttpStatusCode.BadRequest, await paraInativa.Content.ReadAsStringAsync());
        deInativa.StatusCode.Should().Be(HttpStatusCode.BadRequest, await deInativa.Content.ReadAsStringAsync());
    }

    // R2-BE-08: o plano só aceita, para a conta a pagar das parcelas, o que a tela de contas aceita.
    [Fact]
    public async Task Plano_ComFormaDeCartaoOuContaGerencialDeReceita_Retorna400()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);

        var comCartao = await client.EnviarAsync("/api/v1/planos", new ControleFinanceiro.Contracts.Financeiro.Planos.CriarPlanoRequest(
            "Consórcio", null, 100m, 12, fixture.ContaBancariaId,
            fixture.FormaPagamentoCartaoId, fixture.RecebedorId, fixture.ContaGerencialDespesaId));
        var comReceita = await client.EnviarAsync("/api/v1/planos", new ControleFinanceiro.Contracts.Financeiro.Planos.CriarPlanoRequest(
            "Consórcio", null, 100m, 12, fixture.ContaBancariaId,
            fixture.FormaPagamentoManualId, fixture.RecebedorId, fixture.ContaGerencialReceitaId));
        var nomeLongo = await client.EnviarAsync("/api/v1/planos", new ControleFinanceiro.Contracts.Financeiro.Planos.CriarPlanoRequest(
            new string('n', 201), null, 100m, 12, fixture.ContaBancariaId));

        comCartao.StatusCode.Should().Be(HttpStatusCode.BadRequest, await comCartao.Content.ReadAsStringAsync());
        comReceita.StatusCode.Should().Be(HttpStatusCode.BadRequest, await comReceita.Content.ReadAsStringAsync());
        nomeLongo.StatusCode.Should().Be(HttpStatusCode.BadRequest, await nomeLongo.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData("tipo=99")]
    [InlineData("natureza=99")]
    public async Task Movimentacoes_FiltroComEnumInvalido_Retorna400(string filtro)
    {
        using var client = factory.CreateClient();

        var resposta = await client.GetAsync($"/api/v1/movimentacoes?{filtro}");

        resposta.StatusCode.Should().Be(HttpStatusCode.BadRequest, await resposta.Content.ReadAsStringAsync());
    }

    // R2-BE-31: a geração manual pode passar do horizonte rolante, mas não sem teto.
    [Theory]
    [InlineData("contas-pagar")]
    [InlineData("contas-receber")]
    public async Task GerarOcorrencias_AlemDoTeto_Retorna400ENaoGeraNada(string rota)
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        var inicio = new DateOnly(Hoje.Year, Hoje.Month, 15);
        var recorrencia = new RecorrenciaConfigRequest(
            TipoPeriodicidadeRecorrencia.Mensal, TipoDiaRecorrencia.DiaFixo, 15, inicio, null, true, null);
        var id = rota == "contas-pagar"
            ? (await client.CriarContaPagarAsync(ApiTestClient.NovaContaPagar(
                fixture, 100m, inicio, inicio, "Assinatura", recorrencia: recorrencia))).Id
            : await CriarContaReceberRecorrenteAsync(client, fixture, inicio, recorrencia);
        var antes = await ContarOcorrenciasAsync();

        var alem = await client.EnviarAsync($"/api/v1/{rota}/{id}/gerar-ocorrencias",
            new GerarOcorrenciasRecorrenciaRequest(new DateOnly(9999, 12, 31)));
        alem.StatusCode.Should().Be(HttpStatusCode.BadRequest, await alem.Content.ReadAsStringAsync());
        (await ContarOcorrenciasAsync()).Should().Be(antes);

        var dentro = await client.EnviarAsync($"/api/v1/{rota}/{id}/gerar-ocorrencias",
            new GerarOcorrenciasRecorrenciaRequest(HorizonteRecorrencia.LimiteGeracaoManual(Hoje)));
        dentro.StatusCode.Should().Be(HttpStatusCode.OK, await dentro.Content.ReadAsStringAsync());
        (await ContarOcorrenciasAsync()).Should().BeGreaterThan(antes)
            .And.BeLessThanOrEqualTo(HorizonteRecorrencia.MesesMaximoGeracaoManual + 2);
    }

    // R2-BE-23: movimentação realizada com data futura ainda não compõe o saldo atual.
    [Fact]
    public async Task SaldoDaContaBancaria_IgnoraMovimentacaoComDataFutura()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var origem = await client.CriarContaBancariaAsync("Origem", saldoInicial: 1000m);
        var destino = await client.CriarContaBancariaAsync("Destino");

        (await client.EnviarAsync("/api/v1/transferencias",
            new CriarTransferenciaRequest(origem, destino, 100m, Hoje, null))).EnsureSuccessStatusCode();
        (await client.EnviarAsync("/api/v1/transferencias",
            new CriarTransferenciaRequest(origem, destino, 300m, Hoje.AddMonths(2), null))).EnsureSuccessStatusCode();

        var detalhe = await client.GetStringAsync($"/api/v1/contas-bancarias/{origem}");
        using var json = System.Text.Json.JsonDocument.Parse(detalhe);
        json.RootElement.GetProperty("saldoAtual").GetDecimal().Should().Be(900m);
    }

    // R2-BE-13 e R2-BE-35: a limpeza diária expurga chaves de idempotência antigas e recolhe
    // vínculos de anexo cuja conta foi excluída fisicamente.
    [Fact]
    public async Task LimpezaPeriodica_ExpurgaChavesAntigasEAnexosOrfaos()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        var conta = await client.CriarContaPagarAsync(ApiTestClient.NovaContaPagar(fixture, 50m, Hoje, Hoje, "Com anexo"));

        Guid chaveAntiga, chaveRecente, anexoOrfao, anexoComDono;
        using (var preparo = factory.Services.CreateWorkspaceScope())
        {
            var db = preparo.ServiceProvider.GetRequiredService<AppDbContext>();
            var antiga = ChaveIdempotencia.Criar("teste", "chave-antiga", Guid.NewGuid());
            var recente = ChaveIdempotencia.Criar("teste", "chave-recente", Guid.NewGuid());
            db.ChavesIdempotencia.AddRange(antiga, recente);

            var orfao = NovoAnexo("orfao.pdf");
            var comDono = NovoAnexo("com-dono.pdf");
            db.Anexos.AddRange(orfao, comDono);
            db.AnexoVinculos.Add(AnexoVinculo.Criar(orfao.Id, TipoEntidadeAnexo.ContaPagar, Guid.NewGuid()));
            db.AnexoVinculos.Add(AnexoVinculo.Criar(comDono.Id, TipoEntidadeAnexo.ContaPagar, conta.Id));
            await db.SaveChangesAsync();

            var haOitoDias = DateTime.UtcNow.AddDays(-(LimpezaPeriodicaService.RetencaoChavesIdempotenciaDias + 1));
            await db.ChavesIdempotencia.IgnoreQueryFilters().Where(c => c.Id == antiga.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(c => c.CreatedAtUtc, haOitoDias));
            (chaveAntiga, chaveRecente, anexoOrfao, anexoComDono) = (antiga.Id, recente.Id, orfao.Id, comDono.Id);
        }

        using (var scope = factory.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<LimpezaPeriodicaService>().ExecutarAsync(CancellationToken.None);
        }

        using var verificacao = factory.Services.CreateWorkspaceScope();
        var dbVerificacao = verificacao.ServiceProvider.GetRequiredService<AppDbContext>();
        (await dbVerificacao.ChavesIdempotencia.AsNoTracking().Select(c => c.Id).ToListAsync())
            .Should().Contain(chaveRecente).And.NotContain(chaveAntiga);
        (await dbVerificacao.Anexos.AsNoTracking().Select(a => a.Id).ToListAsync())
            .Should().Contain(anexoComDono).And.NotContain(anexoOrfao);
        (await dbVerificacao.AnexoVinculos.AsNoTracking().Select(v => v.AnexoId).ToListAsync())
            .Should().BeEquivalentTo([anexoComDono]);
    }

    [Theory]
    [InlineData("/api/v1/familias/convites/tok3n-s3cr3to", "/api/v1/familias/convites/***")]
    [InlineData("/api/v1/familias/convites/tok3n-s3cr3to/aceitar", "/api/v1/familias/convites/***/aceitar")]
    [InlineData("/api/v1/familias/convites/0f8fad5b-d9cb-469f-a165-70867728950e/regenerar-link",
        "/api/v1/familias/convites/0f8fad5b-d9cb-469f-a165-70867728950e/regenerar-link")]
    [InlineData("/api/v1/familias/convites", "/api/v1/familias/convites")]
    [InlineData("/api/v1/contas-pagar", "/api/v1/contas-pagar")]
    public void CaminhoDeLog_MascaraSoOTokenDoConvite(string caminho, string esperado) =>
        CaminhoDeLog.Mascarar(caminho).Should().Be(esperado);

    private static Anexo NovoAnexo(string nome) =>
        Anexo.Criar(nome, $"anexos/teste/{Guid.NewGuid():N}/{nome}", "application/pdf", 10, new string('a', 64),
            OrigemAnexo.Manual, null, null);

    private async Task<int> ContarOcorrenciasAsync()
    {
        using var scope = factory.Services.CreateWorkspaceScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.ContasPagar.AsNoTracking().CountAsync() + await db.ContasReceber.AsNoTracking().CountAsync();
    }

    private static async Task<Guid> CriarContaReceberRecorrenteAsync(
        HttpClient client, FinancialFixtureSeed.FixtureIds fixture, DateOnly inicio, RecorrenciaConfigRequest recorrencia)
    {
        var resposta = await client.EnviarAsync("/api/v1/contas-receber", new
        {
            dataEmissao = inicio,
            pagadorId = fixture.PagadorId,
            recebedorId = fixture.MembroId,
            dataVencimento = inicio,
            formaPagamentoId = fixture.FormaPagamentoManualId,
            valorOriginal = 100m,
            valorDesconto = 0m,
            valorJuros = 0m,
            valorMulta = 0m,
            quantidadeParcelas = 1,
            descricao = "Mensalidade",
            rateios = new[] { new { contaGerencialId = fixture.ContaGerencialReceitaId, valor = 100m } },
            recorrencia
        });
        return (await resposta.LerAsync<IdCriado>()).Id;
    }

    private sealed record IdCriado(Guid Id);
}
