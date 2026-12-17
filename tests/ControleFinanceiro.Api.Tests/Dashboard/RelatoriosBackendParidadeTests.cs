using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ControleFinanceiro.Api.Tests.Financeiro;
using ControleFinanceiro.Api.Tests.FinanceAI.Agente;
using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Application.Dashboard;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;

namespace ControleFinanceiro.Api.Tests.Dashboard;

/// <summary>
/// DRE, Alertas inteligentes e aging da Inadimplência calculados no backend: a tela (/relatorios/*) e o
/// MCP (buscar_dashboard) devolvem o mesmo resultado. Comparativo mensal valida parâmetros e aceita mês.
/// </summary>
public sealed class RelatoriosBackendParidadeTests(CustomWebApplicationFactory factory) : AgenteTestBase(factory)
{
    private static readonly DateOnly Hoje = DatasNegocio.Hoje;
    private static string Mes => Hoje.ToString("yyyy-MM", CultureInfo.InvariantCulture);

    [Fact]
    public async Task Dre_AlertasInadimplencia_TelaIgualMcp()
    {
        var (scope, f) = await PrepararAsync();
        await using (scope)
        {
            using var client = Factory.CreateClient();
            await PagarAsync(client, f, Hoje.AddDays(-40), Hoje.AddDays(-35), 70m, "Atraso longo");
            await PagarAsync(client, f, Hoje.AddDays(-10), Hoje.AddDays(-3), 30m, "Atraso curto");
            await PagarAsync(client, f, Hoje, Hoje.AddDays(2), 50m, "No prazo");
            await using (var s = NovoEscopo())
                await s.ServiceProvider.GetRequiredService<ControleFinanceiro.Application.Financeiro.Status.AtualizacaoStatusContasService>()
                    .MarcarContasVencidasAsync(CancellationToken.None);
            await using var mcp = NovoEscopo();

            var dre = await client.GetFromJsonAsync<JsonElement>($"/api/v1/relatorios/dre?mesReferencia={Mes}");
            var dreCg = await client.GetFromJsonAsync<JsonElement>($"/api/v1/dashboard/contas-gerenciais/resumo?mesReferencia={Mes}");
            dre.GetProperty("totalDespesas").GetDecimal().Should().Be(dreCg.GetProperty("totalDespesas").GetDecimal());
            dre.GetProperty("resultado").GetDecimal().Should().Be(dreCg.GetProperty("saldo").GetDecimal());
            dre.GetProperty("despesas").EnumerateArray().Sum(l => l.GetProperty("valor").GetDecimal())
                .Should().Be(dre.GetProperty("totalDespesas").GetDecimal());
            var dreMcp = await ChamarAsync(mcp.ServiceProvider, "buscar_dashboard", new { consulta = "dre", competencia = Mes });
            dreMcp["totalDespesas"]!.GetValue<decimal>().Should().Be(dre.GetProperty("totalDespesas").GetDecimal());
            dreMcp["resultado"]!.GetValue<decimal>().Should().Be(dre.GetProperty("resultado").GetDecimal());

            var alertas = await client.GetFromJsonAsync<JsonElement>($"/api/v1/relatorios/alertas-inteligentes?mesReferencia={Mes}");
            var ids = alertas.GetProperty("itens").EnumerateArray().Select(a => a.GetProperty("id").GetString()).ToList();
            ids.Should().Contain("contas-vencidas");
            var alertasMcp = await ChamarAsync(mcp.ServiceProvider, "buscar_dashboard", new { consulta = "alertas_inteligentes", competencia = Mes });
            alertasMcp["itens"]!.AsArray().Select(a => a!["id"]!.GetValue<string>()).Should().Equal(ids);

            var inad = await client.GetFromJsonAsync<JsonElement>($"/api/v1/relatorios/inadimplencia?mesReferencia={Mes}&tipo=pagar");
            inad.GetProperty("quantidade").GetInt32().Should().Be(2);
            inad.GetProperty("valorTotal").GetDecimal().Should().Be(100m);
            inad.GetProperty("maiorAtrasoDias").GetInt32().Should().Be(35);
            var faixas = inad.GetProperty("faixas").EnumerateArray().ToDictionary(x => x.GetProperty("faixa").GetString()!, x => x.GetProperty("valor").GetDecimal());
            faixas["Até 7 dias"].Should().Be(30m);
            faixas["Acima de 30 dias"].Should().Be(70m);
            faixas.Values.Sum().Should().Be(100m);
            var inadMcp = await ChamarAsync(mcp.ServiceProvider, "buscar_dashboard", new { consulta = "inadimplencia", competencia = Mes, tipoInadimplencia = new[] { "pagar" } });
            inadMcp["valorTotal"]!.GetValue<decimal>().Should().Be(100m);
            inadMcp["itens"]!.AsArray().Select(i => i!["faixa"]!.GetValue<string>())
                .Should().Equal(inad.GetProperty("itens").EnumerateArray().Select(i => i.GetProperty("faixa").GetString()));

            (await client.GetAsync($"/api/v1/relatorios/inadimplencia?tipo=outro")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
            (await client.GetAsync($"/api/v1/relatorios/dre?mesReferencia=2026-13")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        }
    }

    [Fact]
    public void Faixas_DeAtraso()
    {
        RelatoriosAppService.FaixaAtraso(0).Should().Be("Até 7 dias");
        RelatoriosAppService.FaixaAtraso(7).Should().Be("Até 7 dias");
        RelatoriosAppService.FaixaAtraso(8).Should().Be("8 a 15 dias");
        RelatoriosAppService.FaixaAtraso(30).Should().Be("16 a 30 dias");
        RelatoriosAppService.FaixaAtraso(31).Should().Be("Acima de 30 dias");
        RelatoriosAppService.DiasAtraso(new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 16)).Should().Be(15);
        RelatoriosAppService.DiasAtraso(new DateOnly(2026, 12, 20), new DateOnly(2026, 12, 16)).Should().Be(0);
    }

    [Fact]
    public async Task ComparativoMensal_ValidaEAceitaMesReferencia_ApiEMcp()
    {
        await Factory.ResetDatabaseAsync();
        using var client = Factory.CreateClient();
        (await client.GetAsync("/api/v1/dashboard/comparativo-mensal?meses=24")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await client.GetAsync("/api/v1/dashboard/comparativo-mensal?mesReferencia=2026-13")).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var resp = await client.GetFromJsonAsync<JsonElement>("/api/v1/dashboard/comparativo-mensal?meses=3&mesReferencia=2026-10");
        resp.GetProperty("itens").EnumerateArray().Select(i => i.GetProperty("competencia").GetString())
            .Should().Equal("2026-08", "2026-09", "2026-10");

        await using var mcp = NovoEscopo();
        var ok = await ChamarAsync(mcp.ServiceProvider, "buscar_dashboard", new { consulta = "comparativo_mensal", competencia = "2026-10", meses = 3 });
        ok["itens"]!.AsArray().Select(i => i!["competencia"]!.GetValue<string>()).Should().Equal("2026-08", "2026-09", "2026-10");
        var erro = await ChamarAsync(mcp.ServiceProvider, "buscar_dashboard", new { consulta = "comparativo_mensal", meses = 24 });
        erro["erro"]!.GetValue<string>().Should().Contain("Meses");
    }

    private static async Task PagarAsync(HttpClient client, FinancialFixtureSeed.FixtureIds f, DateOnly emissao, DateOnly vencimento, decimal valor, string descricao)
    {
        var resp = await client.PostAsJsonAsync("/api/v1/contas-pagar", new
        {
            dataEmissao = emissao.ToString("yyyy-MM-dd"), pagadorId = f.MembroId, recebedorId = f.RecebedorId,
            dataVencimento = vencimento.ToString("yyyy-MM-dd"), formaPagamentoId = f.FormaPagamentoManualId,
            valorOriginal = valor, quantidadeParcelas = 1, descricao,
            rateios = new[] { new { contaGerencialId = f.ContaGerencialDespesaId, valor } }
        });
        resp.StatusCode.Should().Be(HttpStatusCode.Created, await resp.Content.ReadAsStringAsync());
    }
}
