using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using ControleFinanceiro.Api.Tests.Financeiro;
using ControleFinanceiro.Api.Tests.FinanceAI.Agente;
using ControleFinanceiro.Api.Tests.Infrastructure;
using FluentAssertions;

namespace ControleFinanceiro.Api.Tests.Dashboard;

/// <summary>
/// Paridade tela/API × MCP do Dashboard e Relatórios: a mesma entrada pelo endpoint da tela e pela
/// ferramenta do MCP produz os mesmos números (mesmo serviço, mesmos filtros).
/// </summary>
public sealed class ParidadeDashboardMcpTests(CustomWebApplicationFactory factory) : AgenteTestBase(factory)
{
    private static readonly DateOnly Mes = new(DatasNegocio.Hoje.Year, DatasNegocio.Hoje.Month, 1);
    private static string Competencia => Mes.ToString("yyyy-MM", CultureInfo.InvariantCulture);
    private static string Dia(int d) => Mes.AddDays(d - 1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static decimal Num(JsonElement e, string campo) => e.GetProperty(campo).GetDecimal();

    [Fact]
    public async Task FluxoCaixa_ResumoAnomaliasCategoriasResponsaveis_MesmoResultadoDaTela()
    {
        var (scope, f) = await PrepararAsync();
        await using (scope)
        {
            using var client = Factory.CreateClient();
            await CriarContasAsync(client, f);
            await using var mcp = NovoEscopo();

            // Fluxo de caixa: mesmo saldo inicial, dias e totais, com filtro de conta e visão.
            foreach (var visao in new[] { "Caixa", "Economica" })
            {
                var tela = await client.GetFromJsonAsync<JsonElement>(
                    $"/api/v1/dashboard/fluxo-caixa?mesReferencia={Competencia}&visao={visao}&contaBancariaIds={f.ContaBancariaId}");
                var ferramenta = await ChamarAsync(mcp.ServiceProvider, "buscar_dashboard", new
                {
                    consulta = "fluxo_caixa", competencia = Competencia, visao, contaBancariaIds = new[] { f.ContaBancariaId }
                });
                var itensTela = tela.GetProperty("itens").EnumerateArray().ToList();
                var itensMcp = ferramenta["itens"]!.AsArray();
                itensMcp.Count.Should().Be(itensTela.Count);
                ferramenta["totalSaidas"]!.GetValue<decimal>().Should().Be(itensTela.Sum(i => Num(i, "saidasPrevistas")));
                ferramenta["totalEntradas"]!.GetValue<decimal>().Should().Be(itensTela.Sum(i => Num(i, "entradasPrevistas")));
                ferramenta["saldoInicial"]!.GetValue<decimal>().Should().Be(Num(itensTela[0], "saldoInicial"));
                ferramenta["saldoFinalPrevisto"]!.GetValue<decimal>().Should().Be(Num(itensTela[^1], "saldoFinalPrevisto"));
            }

            // Resumo com filtro de conta bancária.
            var resumoTela = await client.GetFromJsonAsync<JsonElement>(
                $"/api/v1/dashboard/resumo?mesReferencia={Competencia}&contaBancariaIds={f.ContaBancariaId}");
            var resumoMcp = await ChamarAsync(mcp.ServiceProvider, "buscar_dashboard", new
            {
                consulta = "resumo", competencia = Competencia, contaBancariaIds = new[] { f.ContaBancariaId }
            });
            resumoMcp["totalAPagar"]!.GetValue<decimal>().Should().Be(Num(resumoTela, "totalAPagar"));
            resumoMcp["totalAReceber"]!.GetValue<decimal>().Should().Be(Num(resumoTela, "totalAReceber"));
            resumoMcp["saldoAtual"]!.GetValue<decimal>().Should().Be(Num(resumoTela, "saldoAtual"));

            // Anomalias.
            var anomTela = await client.GetFromJsonAsync<JsonElement>($"/api/v1/dashboard/anomalias?mesReferencia={Competencia}");
            var anomMcp = await ChamarAsync(mcp.ServiceProvider, "buscar_dashboard", new { consulta = "anomalias", competencia = Competencia });
            anomMcp["contasAnalisadas"]!.GetValue<int>().Should().Be(anomTela.GetProperty("contasAnalisadas").GetInt32());
            anomMcp["itens"]!.AsArray().Count.Should().Be(anomTela.GetProperty("itens").GetArrayLength());

            // Contas gerenciais com tipo e responsável.
            var cgTela = await client.GetFromJsonAsync<JsonElement>(
                $"/api/v1/dashboard/contas-gerenciais/resumo?mesReferencia={Competencia}&tipo=Despesa&responsavelId={f.MembroId}");
            var cgMcp = await ChamarAsync(mcp.ServiceProvider, "buscar_dashboard", new
            {
                consulta = "contas_gerenciais_resumo", competencia = Competencia, tipo = "Despesa", responsavelId = f.MembroId
            });
            cgMcp["totalDespesas"]!.GetValue<decimal>().Should().Be(Num(cgTela, "totalDespesas"));
            cgMcp["totalReceitas"]!.GetValue<decimal>().Should().Be(Num(cgTela, "totalReceitas"));
            cgMcp["itens"]!.AsArray().Count.Should().Be(cgTela.GetProperty("itens").GetArrayLength());

            // Responsáveis (despesas e receitas).
            var respTela = await client.GetFromJsonAsync<JsonElement>($"/api/v1/dashboard/responsaveis/resumo?mesReferencia={Competencia}");
            var respMcp = await ChamarAsync(mcp.ServiceProvider, "buscar_dashboard", new { consulta = "responsaveis_resumo", competencia = Competencia });
            respMcp["totalDespesas"]!.GetValue<decimal>().Should().Be(Num(respTela, "totalDespesas"));
            respMcp["totalReceitas"]!.GetValue<decimal>().Should().Be(Num(respTela, "totalReceitas"));
        }
    }

    [Fact]
    public async Task Previsoes_VariosValoresDeOrigemEStatus_ValidadosNoBackend()
    {
        var (scope, f) = await PrepararAsync();
        await using (scope)
        {
            using var client = Factory.CreateClient();
            await CriarContasAsync(client, f);
            await using var mcp = NovoEscopo();

            var tela = await client.GetFromJsonAsync<JsonElement>(
                $"/api/v1/dashboard/central-previsao/resumo?mesReferencia={Competencia}&origem=Parcela&origem=Recorrencia&status=Substituido&status=Realizado");
            tela.GetProperty("origem").GetArrayLength().Should().Be(2);
            var ferramenta = await ChamarAsync(mcp.ServiceProvider, "buscar_dashboard", new
            {
                consulta = "central_previsao_resumo", competencia = Competencia,
                origem = new[] { "Parcela", "Recorrencia" }, status = new[] { "Substituido", "Realizado" }
            });
            ferramenta["itens"]!.AsArray().Sum(i => i!["valorTotal"]!.GetValue<decimal>())
                .Should().Be(tela.GetProperty("itens").EnumerateArray().Sum(i => Num(i, "valorTotal")));

            var itensTela = await client.GetFromJsonAsync<JsonElement>(
                $"/api/v1/dashboard/central-previsao/itens?mesReferencia={Competencia}&data={Dia(10)}&status=Substituido");
            var itensMcp = await ChamarAsync(mcp.ServiceProvider, "buscar_dashboard", new
            {
                consulta = "central_previsao_itens", competencia = Competencia, data = Dia(10), status = new[] { "Substituido" }
            });
            itensMcp["itens"]!.AsArray().Count.Should().Be(itensTela.GetProperty("itens").GetArrayLength());

            (await client.GetAsync($"/api/v1/dashboard/central-previsao/resumo?mesReferencia={Competencia}&origem=99"))
                .StatusCode.Should().Be(HttpStatusCode.BadRequest);
            (await client.GetAsync($"/api/v1/dashboard/central-previsao/itens?status=Inexistente"))
                .StatusCode.Should().Be(HttpStatusCode.BadRequest);
            var erro = await ChamarAsync(mcp.ServiceProvider, "buscar_dashboard", new { consulta = "central_previsao_resumo", origem = new[] { "Inexistente" } });
            erro["erro"]!.GetValue<string>().Should().Contain("origem");
        }
    }

    [Fact]
    public async Task ProjetarFluxo_AgendaPendencias_PlanosInvestimentosSaldoCartoes_IguaisATela()
    {
        var (scope, f) = await PrepararAsync();
        await using (scope)
        {
            using var client = Factory.CreateClient();
            await CriarContasAsync(client, f);
            await using var mcp = NovoEscopo();
            var hoje = DatasNegocio.Hoje.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

            var fluxoTela = await client.GetFromJsonAsync<JsonElement>($"/api/v1/dashboard/fluxo-caixa?dataInicial={hoje}&dias=20");
            var projecao = await ChamarAsync(mcp.ServiceProvider, "projetar_fluxo_caixa", new { dias = 20 });
            var dias = fluxoTela.GetProperty("itens").EnumerateArray().ToList();
            projecao["totalSaidas"]!.GetValue<decimal>().Should().Be(dias.Sum(i => Num(i, "saidasPrevistas")));
            projecao["saldoFinalPrevisto"]!.GetValue<decimal>().Should().Be(Num(dias[^1], "saldoFinalPrevisto"));

            // Pendências: os mesmos totais do resumo do dashboard (mesma lista).
            var resumo = await client.GetFromJsonAsync<JsonElement>($"/api/v1/dashboard/resumo?dataReferencia={hoje}&diasProjetados=30");
            var pend = await ChamarAsync(mcp.ServiceProvider, "buscar_agenda", new { modo = "pendencias", dias = 30 });
            pend["aPagar"]!["valorTotal"]!.GetValue<decimal>().Should().Be(Num(resumo, "totalAPagar"));
            pend["aReceber"]!["valorTotal"]!.GetValue<decimal>().Should().Be(Num(resumo, "totalAReceber"));
            pend["aPagar"]!["total"]!.GetValue<int>().Should().Be(resumo.GetProperty("quantidadeAPagar").GetInt32());

            var resumoMes = await client.GetFromJsonAsync<JsonElement>($"/api/v1/dashboard/resumo?mesReferencia={Competencia}");
            var agenda = await ChamarAsync(mcp.ServiceProvider, "buscar_agenda", new { modo = "agenda", mes = Mes.Month, ano = Mes.Year });
            agenda["totalItens"]!.GetValue<int>().Should().Be(resumoMes.GetProperty("quantidadeAVencer").GetInt32());
            agenda["itens"]!.AsArray().Take(10).Select(i => i!["id"]!.GetValue<Guid>())
                .Should().Equal(resumoMes.GetProperty("contasAVencer").EnumerateArray().Select(i => i.GetProperty("id").GetGuid()));

            // Planos: padrão = cancelado=false (concluídos aparecem), como o card do dashboard.
            var planosTela = await client.GetFromJsonAsync<JsonElement>("/api/v1/planos?cancelado=false&pageSize=100");
            var planos = await ChamarAsync(mcp.ServiceProvider, "buscar_planos", new { });
            planos["total"]!.GetValue<int>().Should().Be(planosTela.GetProperty("totalItems").GetInt32());

            var invTela = await client.GetFromJsonAsync<JsonElement>("/api/v1/investimentos?encerrado=false&pageSize=100");
            var inv = await ChamarAsync(mcp.ServiceProvider, "buscar_investimentos", new { });
            inv["total"]!.GetValue<int>().Should().Be(invTela.GetProperty("totalItems").GetInt32());

            var contasTela = await client.GetFromJsonAsync<JsonElement>("/api/v1/contas-bancarias?ativo=true&pageSize=100");
            var saldo = await ChamarAsync(mcp.ServiceProvider, "buscar_saldo_atual", new { });
            saldo["totalGeral"]!.GetValue<decimal>().Should().Be(contasTela.GetProperty("items").EnumerateArray().Sum(c => Num(c, "saldoAtual")));

            var cartoesTela = await client.GetFromJsonAsync<JsonElement>("/api/v1/cartoes?ativo=true&pageSize=100");
            var cartoes = await ChamarAsync(mcp.ServiceProvider, "listar_cartoes", new { });
            cartoes["total"]!.GetValue<int>().Should().Be(cartoesTela.GetProperty("totalItems").GetInt32());

            var orcTela = await client.GetFromJsonAsync<JsonElement>($"/api/v1/orcamentos?competencia={Competencia}");
            var orc = await ChamarAsync(mcp.ServiceProvider, "buscar_metas_orcamento", new { competencia = Competencia, apenasComMeta = false });
            orc["totalGasto"]!.GetValue<decimal>().Should().Be(Num(orcTela, "totalRealizado"));
            orc["metas"]!.AsArray().Count.Should().Be(orcTela.GetProperty("itens").GetArrayLength());
        }
    }

    [Fact]
    public async Task Alertas_ListaIgualATela_EDispensarPeloMcpSomeDaTela()
    {
        var (scope, f) = await PrepararAsync();
        await using (scope)
        {
            using var client = Factory.CreateClient();
            await PagarAsync(client, f, DatasNegocio.Hoje.AddDays(-20), DatasNegocio.Hoje.AddDays(-3), 55m, "Vencida alerta");
            await using var mcp = NovoEscopo();

            var tela = await client.GetFromJsonAsync<JsonElement>("/api/v1/alertas/ativos");
            var lista = await ChamarAsync(mcp.ServiceProvider, "buscar_alertas", new { });
            lista["total"]!.GetValue<int>().Should().Be(tela.GetArrayLength());
            if (tela.GetArrayLength() == 0) return;

            var alerta = tela[0];
            var args = new { tipo = alerta.GetProperty("tipo").GetString(), chave = alerta.GetProperty("chave").GetString() };
            var resumo = await ChamarAsync(mcp.ServiceProvider, "dispensar_alerta", args);
            resumo["status"]!.GetValue<string>().Should().Be("aguardando_confirmacao", resumo.ToJsonString());
            var comCodigo = JsonSerializer.SerializeToNode(args)!.AsObject();
            comCodigo["confirmacao"] = resumo["confirmacao"]!.GetValue<string>();
            var resultado = await ChamarAsync(mcp.ServiceProvider, "dispensar_alerta", comCodigo.ToJsonString());
            resultado["sucesso"]!.GetValue<bool>().Should().BeTrue(resultado.ToJsonString());

            // Mesmo efeito do botão: some da lista do usuário que dispensou (o MCP age como o usuário do contexto).
            var depoisMcp = await ChamarAsync(mcp.ServiceProvider, "buscar_alertas", new { });
            depoisMcp["total"]!.GetValue<int>().Should().Be(tela.GetArrayLength() - 1);
            var todos = await ChamarAsync(mcp.ServiceProvider, "buscar_alertas", new { todosOsCanais = true });
            todos["total"]!.GetValue<int>().Should().BeGreaterThanOrEqualTo(tela.GetArrayLength());

            var invalido = await ChamarAsync(mcp.ServiceProvider, "dispensar_alerta", new { tipo = "NaoExiste", chave = "x" });
            invalido.ToJsonString().Should().NotContain("\"sucesso\":true");
        }
    }

    private static async Task CriarContasAsync(HttpClient client, FinancialFixtureSeed.FixtureIds f)
    {
        await PagarAsync(client, f, Mes, Mes.AddDays(9), 120m, "Luz");
        await PagarAsync(client, f, Mes, Mes.AddDays(9), 80m, "Água");
        await PagarAsync(client, f, Mes.AddDays(1), Mes.AddDays(19), 300m, "Escola");
        var r = await client.PostAsJsonAsync("/api/v1/contas-receber", new
        {
            dataEmissao = Dia(1), pagadorId = f.PagadorId, recebedorId = f.MembroId, dataVencimento = Dia(15),
            formaPagamentoId = f.FormaPagamentoManualId, valorOriginal = 1000m, quantidadeParcelas = 1, descricao = "Salário",
            contaBancariaId = f.ContaBancariaId,
            rateios = new[] { new { contaGerencialId = f.ContaGerencialReceitaId, valor = 1000m } }
        });
        r.StatusCode.Should().Be(HttpStatusCode.Created, await r.Content.ReadAsStringAsync());
    }

    private static async Task PagarAsync(HttpClient client, FinancialFixtureSeed.FixtureIds f, DateOnly emissao, DateOnly vencimento, decimal valor, string descricao)
    {
        var resp = await client.PostAsJsonAsync("/api/v1/contas-pagar", new
        {
            dataEmissao = emissao.ToString("yyyy-MM-dd"), pagadorId = f.MembroId, recebedorId = f.RecebedorId,
            dataVencimento = vencimento.ToString("yyyy-MM-dd"), formaPagamentoId = f.FormaPagamentoManualId,
            valorOriginal = valor, quantidadeParcelas = 1, descricao, contaBancariaId = f.ContaBancariaId,
            rateios = new[] { new { contaGerencialId = f.ContaGerencialDespesaId, valor } }
        });
        resp.StatusCode.Should().Be(HttpStatusCode.Created, await resp.Content.ReadAsStringAsync());
    }
}
