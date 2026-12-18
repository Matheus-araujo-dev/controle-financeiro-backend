using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using ControleFinanceiro.Api.Tests.Financeiro;
using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Domain.Financeiro;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ControleFinanceiro.Api.Tests.FinanceAI.Agente;

/// <summary>
/// Paridade tela = API = MCP no cancelamento: conta de recorrência pergunta se pausa a recorrência e
/// conta de compra planejada pergunta se cancela o planejamento. Sem padrão: sem a escolha, a API
/// recusa (400) e o MCP devolve a pergunta sem gravar; com a mesma escolha, API e MCP dão o mesmo resultado.
/// </summary>
public sealed class CancelarEscolhasParidadeTests(CustomWebApplicationFactory factory) : AgenteTestBase(factory)
{
    private static string Data(int dias) => DateTime.UtcNow.Date.AddDays(dias).ToString("yyyy-MM-dd");

    private static async Task<Guid> CriarRecorrenteAsync(HttpClient client, FinancialFixtureSeed.FixtureIds f, bool receber, string descricao)
    {
        var data = Data(5);
        var recorrencia = new
        {
            tipoPeriodicidade = "Mensal", tipoDia = "DiaFixo", diaOrdemMensal = DateTime.UtcNow.Date.AddDays(5).Day,
            dataInicio = data, permiteEdicaoOcorrenciaIndividual = true
        };
        object payload = receber
            ? new
            {
                dataEmissao = data, dataVencimento = data, recebedorId = f.MembroId, pagadorId = f.PagadorId,
                formaPagamentoId = f.FormaPagamentoManualId, valorOriginal = 100m, quantidadeParcelas = 1, descricao,
                rateios = new[] { new { contaGerencialId = f.ContaGerencialReceitaId, valor = 100m } }, recorrencia
            }
            : new
            {
                dataEmissao = data, dataVencimento = data, recebedorId = f.RecebedorId, pagadorId = f.MembroId,
                formaPagamentoId = f.FormaPagamentoManualId, valorOriginal = 100m, quantidadeParcelas = 1, descricao,
                rateios = new[] { new { contaGerencialId = f.ContaGerencialDespesaId, valor = 100m } }, recorrencia
            };
        var resposta = await client.PostAsJsonAsync(receber ? "/api/v1/contas-receber" : "/api/v1/contas-pagar", payload);
        resposta.EnsureSuccessStatusCode();
        return (await resposta.Content.ReadFromJsonAsync<JsonObject>())!["id"]!.GetValue<Guid>();
    }

    private static async Task<(Guid ContaId, Guid CompraId)> CriarDeCompraPlanejadaAsync(HttpClient client, FinancialFixtureSeed.FixtureIds f, string titulo)
    {
        var compra = await client.PostAsJsonAsync("/api/v1/compras-planejadas", new
        {
            titulo, descricao = "Teste de paridade", valorEstimado = 450m, dataDesejada = Data(10), prioridade = "Alta", status = "Planejada",
            parcelavel = true, quantidadeParcelasDesejada = 2, contaGerencialId = f.ContaGerencialDespesaId, pagadorId = f.PagadorId
        });
        compra.EnsureSuccessStatusCode();
        var compraId = (await compra.Content.ReadFromJsonAsync<JsonObject>())!["id"]!.GetValue<Guid>();

        var conta = await client.PostAsJsonAsync("/api/v1/contas-pagar", new
        {
            origemCompraPlanejadaId = compraId, dataEmissao = Data(0), pagadorId = f.PagadorId, recebedorId = f.RecebedorId,
            dataVencimento = Data(10), formaPagamentoId = f.FormaPagamentoManualId, valorOriginal = 450m, quantidadeParcelas = 1,
            descricao = titulo, rateios = new[] { new { contaGerencialId = f.ContaGerencialDespesaId, valor = 450m } }
        });
        conta.EnsureSuccessStatusCode();
        return ((await conta.Content.ReadFromJsonAsync<JsonObject>())!["id"]!.GetValue<Guid>(), compraId);
    }

    private async Task<(Guid Status, bool RegraAtiva)> EstadoRecorrenteAsync(Guid id, bool receber)
    {
        await using var escopo = NovoEscopo();
        var db = escopo.ServiceProvider.GetRequiredService<IAppDbContext>();
        Guid status; Guid? regraId;
        if (receber)
        {
            var c = await db.ContasReceber.AsNoTracking().SingleAsync(x => x.Id == id);
            (status, regraId) = (c.StatusContaId, c.RegraRecorrenciaId);
        }
        else
        {
            var c = await db.ContasPagar.AsNoTracking().SingleAsync(x => x.Id == id);
            (status, regraId) = (c.StatusContaId, c.RegraRecorrenciaId);
        }
        var regra = await db.RegrasRecorrencia.AsNoTracking().SingleAsync(x => x.Id == regraId!.Value);
        return (status, regra.Ativa);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public async Task Recorrente_SemEscolhaPergunta_EComMesmaEscolhaApiEMcpDaoOMesmoResultado(bool receber, bool pausar)
    {
        var (scope, f) = await PrepararAsync();
        await using (scope)
        {
            using var client = Factory.CreateClient();
            var rota = receber ? "contas-receber" : "contas-pagar";
            var tipo = receber ? "receber" : "pagar";
            var viaApi = await CriarRecorrenteAsync(client, f, receber, "Recorrente API");
            var viaMcp = await CriarRecorrenteAsync(client, f, receber, "Recorrente MCP");

            // Sem escolha: API recusa e MCP pergunta; nada é gravado.
            (await client.PostAsJsonAsync($"/api/v1/{rota}/{viaApi}/cancelar", new { })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
            var semEscolha = await ChamarAsync(scope.ServiceProvider, "cancelar_lancamento", new { id = viaMcp, tipo });
            Status(semEscolha).Should().Be("incompleto", semEscolha.ToJsonString());
            Campos(semEscolha).Should().Contain("pausarRecorrencia");
            semEscolha["confirmacao"].Should().BeNull();
            var antesApi = await EstadoRecorrenteAsync(viaApi, receber);
            antesApi.Status.Should().NotBe(StatusConta.CanceladaId);
            antesApi.RegraAtiva.Should().BeTrue();
            var antesMcp = await EstadoRecorrenteAsync(viaMcp, receber);
            antesMcp.Status.Should().NotBe(StatusConta.CanceladaId);
            antesMcp.RegraAtiva.Should().BeTrue();

            // Com a mesma escolha: mesmo efeito.
            (await client.PostAsJsonAsync($"/api/v1/{rota}/{viaApi}/cancelar", new { pausarRecorrenciaRelacionada = pausar })).EnsureSuccessStatusCode();
            var args = new { id = viaMcp, tipo, pausarRecorrencia = pausar };
            var previa = await ChamarAsync(scope.ServiceProvider, "cancelar_lancamento", args);
            Preenchido(previa, "pausarRecorrencia").Should().StartWith(pausar ? "sim" : "não");
            await ConfirmarAsync(scope.ServiceProvider, "cancelar_lancamento", args);

            var api = await EstadoRecorrenteAsync(viaApi, receber);
            var mcp = await EstadoRecorrenteAsync(viaMcp, receber);
            api.Should().Be((StatusConta.CanceladaId, !pausar));
            mcp.Should().Be(api);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CompraPlanejada_SemEscolhaPergunta_EComMesmaEscolhaApiEMcpDaoOMesmoResultado(bool cancelarPlanejamento)
    {
        var (scope, f) = await PrepararAsync();
        await using (scope)
        {
            using var client = Factory.CreateClient();
            var (contaApi, compraApi) = await CriarDeCompraPlanejadaAsync(client, f, "Planejada API");
            var (contaMcp, compraMcp) = await CriarDeCompraPlanejadaAsync(client, f, "Planejada MCP");

            (await client.PostAsJsonAsync($"/api/v1/contas-pagar/{contaApi}/cancelar", new { })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
            var semEscolha = await ChamarAsync(scope.ServiceProvider, "cancelar_lancamento", new { id = contaMcp, tipo = "pagar" });
            Status(semEscolha).Should().Be("incompleto", semEscolha.ToJsonString());
            Campos(semEscolha).Should().Contain("cancelarPlanejamento");

            (await client.PostAsJsonAsync($"/api/v1/contas-pagar/{contaApi}/cancelar", new { cancelarPlanejamentoRelacionado = cancelarPlanejamento }))
                .EnsureSuccessStatusCode();
            var args = new { id = contaMcp, tipo = "pagar", cancelarPlanejamento };
            await ConfirmarAsync(scope.ServiceProvider, "cancelar_lancamento", args);

            await using var novo = NovoEscopo();
            var db = novo.ServiceProvider.GetRequiredService<IAppDbContext>();
            var compras = await db.ComprasPlanejadas.AsNoTracking().Where(x => x.Id == compraApi || x.Id == compraMcp).ToListAsync();
            compras.Select(x => x.Status).Distinct().Should().ContainSingle();
            (await db.ContasPagar.AsNoTracking().Where(x => x.Id == contaApi || x.Id == contaMcp).ToListAsync())
                .Should().OnlyContain(x => x.StatusContaId == StatusConta.CanceladaId);
        }
    }
}
