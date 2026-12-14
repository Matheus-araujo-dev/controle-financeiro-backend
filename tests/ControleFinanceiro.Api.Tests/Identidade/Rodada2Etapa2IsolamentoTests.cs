using System.Net;
using System.Net.Http.Json;
using ControleFinanceiro.Api.Tests.Financeiro;
using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Contracts.Alertas;
using ControleFinanceiro.Contracts.Conciliacao;
using ControleFinanceiro.Contracts.Financeiro.Common;
using ControleFinanceiro.Contracts.Financeiro.ContasPagar;
using ControleFinanceiro.Domain.Conciliacao;
using ControleFinanceiro.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ControleFinanceiro.Api.Tests.Identidade;

/// <summary>
/// Isolamento entre famílias dos endpoints novos da etapa 2: liquidação em lote, cancelamento de
/// importação, inscrição de push do dispositivo e listagens com os campos novos.
/// </summary>
public sealed class Rodada2Etapa2IsolamentoTests
{
    private static object Inscricao(string endpoint) => new
    {
        endpoint,
        p256dh = "BNcRdreALRFXTkOOUHK1EtK2wtZ5MZwwHQLHOfz9In4wBLCBPpoWm1E5EFw1JXa1w==",
        auth = "tBHItJI5svbpez7KI4CCXg=="
    };

    [Fact]
    public async Task LiquidacaoEmLote_NaoAlcancaContaDeOutraFamilia()
    {
        await using var host = await HostVariasFamilias.CriarAsync();
        var (ana, _) = await host.EntrarAsync("ana");
        var (bruno, _) = await host.EntrarAsync("bruno");
        var fixtureAna = await FinancialFixtureSeed.CreateAsync(ana);
        var fixtureBruno = await FinancialFixtureSeed.CreateAsync(bruno);
        var contaDaAna = await ana.CriarContaPagarAsync(ApiTestClient.NovaContaPagar(
            fixtureAna, 100m, DatasNegocio.Hoje, DatasNegocio.Hoje, "Conta da Ana"));

        var resposta = await bruno.PostAsJsonAsync("/api/v1/contas-pagar/liquidar-lote",
            new LiquidarContasLoteRequest([contaDaAna.Id], DatasNegocio.Hoje, fixtureBruno.ContaBancariaId));

        resposta.StatusCode.Should().Be(HttpStatusCode.OK, await resposta.Content.ReadAsStringAsync());
        var lote = (await resposta.Content.ReadFromJsonAsync<LiquidacaoLoteResponse>())!;
        lote.Liquidadas.Should().Be(0);
        lote.Itens.Single().Erro.Should().Be("Conta não encontrada.");
        (await ana.ObterAsync<ContaPagarDetalheResponse>($"/api/v1/contas-pagar/{contaDaAna.Id}"))!
            .StatusCodigo.Should().NotBe("LIQUIDADA");

        // E a conta bancária de outra família não serve para liquidar a própria conta.
        var contaDoBruno = await bruno.CriarContaPagarAsync(ApiTestClient.NovaContaPagar(
            fixtureBruno, 50m, DatasNegocio.Hoje, DatasNegocio.Hoje, "Conta do Bruno"));
        var comContaAlheia = await bruno.PostAsJsonAsync("/api/v1/contas-pagar/liquidar-lote",
            new LiquidarContasLoteRequest([contaDoBruno.Id], DatasNegocio.Hoje, fixtureAna.ContaBancariaId));
        (await comContaAlheia.Content.ReadFromJsonAsync<LiquidacaoLoteResponse>())!.Liquidadas.Should().Be(0);
    }

    [Fact]
    public async Task CancelarImportacao_DeOutraFamilia_Retorna404ENaoAltera()
    {
        await using var host = await HostVariasFamilias.CriarAsync();
        var (_, sessaoAna) = await host.EntrarAsync("ana");
        var (bruno, _) = await host.EntrarAsync("bruno");
        Guid importacaoId;
        await using (var scope = host.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.DefinirWorkspaceCorrente(sessaoAna.Usuario.Familia.Id);
            var importacao = ImportacaoFatura.Criar("fatura.csv", FormatoArquivo.Csv, new string('a', 64), 10, null, null);
            db.ImportacoesFatura.Add(importacao);
            await db.SaveChangesAsync();
            importacaoId = importacao.Id;
        }

        var cancelar = await bruno.PostAsync($"/api/v1/faturas/importacoes/{importacaoId}/cancelar", null);

        cancelar.StatusCode.Should().Be(HttpStatusCode.NotFound);
        await using var conferencia = host.Services.CreateAsyncScope();
        var banco = conferencia.ServiceProvider.GetRequiredService<AppDbContext>();
        (await banco.ImportacoesFatura.IgnoreQueryFilters().SingleAsync(x => x.Id == importacaoId))
            .Status.Should().Be(StatusImportacaoFatura.Processando);
    }

    [Fact]
    public async Task RemoverPushDoDispositivo_SoApagaAInscricaoDoProprioUsuario()
    {
        await using var host = await HostVariasFamilias.CriarAsync();
        var (ana, _) = await host.EntrarAsync("ana");
        var (bruno, _) = await host.EntrarAsync("bruno");
        const string endpoint = "https://fcm.googleapis.com/fcm/send/dispositivo-compartilhado";
        const string outro = "https://fcm.googleapis.com/fcm/send/outro-dispositivo-da-ana";
        (await ana.PostAsJsonAsync("/api/v1/alertas/push/subscriptions", Inscricao(endpoint))).StatusCode.Should().Be(HttpStatusCode.Created);
        (await ana.PostAsJsonAsync("/api/v1/alertas/push/subscriptions", Inscricao(outro))).StatusCode.Should().Be(HttpStatusCode.Created);
        (await bruno.PostAsJsonAsync("/api/v1/alertas/push/subscriptions", Inscricao(endpoint))).StatusCode.Should().Be(HttpStatusCode.Created);

        var remover = await bruno.PostAsJsonAsync("/api/v1/alertas/push/subscriptions/remover-dispositivo",
            new RemoverPushSubscriptionDoDispositivoRequest(endpoint));
        var deNovo = await bruno.PostAsJsonAsync("/api/v1/alertas/push/subscriptions/remover-dispositivo",
            new RemoverPushSubscriptionDoDispositivoRequest(endpoint));

        remover.StatusCode.Should().Be(HttpStatusCode.NoContent);
        deNovo.StatusCode.Should().Be(HttpStatusCode.NoContent, "remover o que já saiu não é erro");
        (await bruno.GetFromJsonAsync<List<PushSubscriptionResponse>>("/api/v1/alertas/push/subscriptions"))!.Should().BeEmpty();
        (await ana.GetFromJsonAsync<List<PushSubscriptionResponse>>("/api/v1/alertas/push/subscriptions"))!
            .Select(x => x.Endpoint).Should().BeEquivalentTo([endpoint, outro]);

        var semEndpoint = await bruno.PostAsJsonAsync("/api/v1/alertas/push/subscriptions/remover-dispositivo", new { });
        semEndpoint.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Recorrencias_ExpoemOsIdsDasPessoas_SoDaPropriaFamilia()
    {
        await using var host = await HostVariasFamilias.CriarAsync();
        var (ana, _) = await host.EntrarAsync("ana");
        var (bruno, _) = await host.EntrarAsync("bruno");
        var f = await FinancialFixtureSeed.CreateAsync(ana);
        await FinancialFixtureSeed.CreateAsync(bruno);
        await ana.CriarContaPagarAsync(ApiTestClient.NovaContaPagar(
            f, 90m, DatasNegocio.Hoje, DatasNegocio.Hoje, "Assinatura", pagadorId: f.PagadorId,
            recorrencia: new RecorrenciaConfigRequest(
                TipoPeriodicidadeRecorrencia.Mensal, TipoDiaRecorrencia.DiaFixo, 10, null, null, true, null)));

        var daAna = (await ana.ObterAsync<RecorrenciaListResponse>("/api/v1/recorrencias"))!;
        var doBruno = (await bruno.ObterAsync<RecorrenciaListResponse>("/api/v1/recorrencias"))!;

        var item = daAna.Items.Should().ContainSingle().Subject;
        item.PessoaId.Should().Be(f.RecebedorId);
        item.PessoaSecundariaId.Should().Be(f.PagadorId);
        doBruno.Items.Should().BeEmpty();
    }
}
