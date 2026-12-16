using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using ControleFinanceiro.Api.Tests.Financeiro;
using ControleFinanceiro.Api.Tests.Infrastructure;
using FluentAssertions;

namespace ControleFinanceiro.Api.Tests.FinanceAI.Agente;

/// <summary>
/// PR-3/PR-9 da paridade: as leituras de lançamentos do MCP (buscar_contas_a_pagar/receber,
/// buscar_movimentacoes, buscar_transferencias) passam pelo mesmo QueryService/AppService da
/// tela. Com os mesmos filtros, API e MCP devolvem os mesmos itens e os mesmos totais.
/// </summary>
public sealed class ParidadeLeiturasLancamentosTests(CustomWebApplicationFactory factory) : AgenteTestBase(factory)
{
    // Padrão da tela (e agora do MCP) sem status: Pendente + Vencida.
    private const string StatusSemCancelada = "statusCodigos=PENDENTE&statusCodigos=VENCIDA";
    private const string TodosMenosCancelada =
        "statusCodigos=PENDENTE&statusCodigos=VENCIDA&statusCodigos=PARCIAL&statusCodigos=LIQUIDADA&statusCodigos=EM_FATURA&statusCodigos=FUTURO";

    private static async Task<Guid> CriarContaAsync(HttpClient client, string rota, object corpo)
    {
        var resposta = await client.PostAsJsonAsync(rota, corpo);
        resposta.StatusCode.Should().Be(HttpStatusCode.Created, await resposta.Content.ReadAsStringAsync());
        return JsonNode.Parse(await resposta.Content.ReadAsStringAsync())!["id"]!.GetValue<Guid>();
    }

    private static object ContaPagar(FinancialFixtureSeed.FixtureIds f, string descricao, decimal valor, string vencimento,
        int parcelas = 1, Guid? cartaoId = null) => new
    {
        dataEmissao = "2026-03-01",
        pagadorId = f.PagadorId,
        recebedorId = f.RecebedorId,
        dataVencimento = vencimento,
        formaPagamentoId = cartaoId is null ? f.FormaPagamentoManualId : f.FormaPagamentoCartaoId,
        cartaoId,
        valorOriginal = valor,
        valorDesconto = 0m,
        valorJuros = 0m,
        valorMulta = 0m,
        quantidadeParcelas = parcelas,
        descricao,
        rateios = new[] { new { contaGerencialId = f.ContaGerencialDespesaId, valor } }
    };

    private static HashSet<Guid> Ids(JsonNode? lista, string campo = "id") =>
        lista!.AsArray().Select(x => x![campo]!.GetValue<Guid>()).ToHashSet();

    [Fact]
    public async Task ContasAPagar_MesmosFiltros_MesmosItensETotais()
    {
        var (scope, f) = await PrepararAsync();
        await using (scope)
        {
            using var client = Factory.CreateClient();
            await CriarContaAsync(client, "/api/v1/contas-pagar", ContaPagar(f, "Conta de Luz", 120.50m, "2026-04-10"));
            await CriarContaAsync(client, "/api/v1/contas-pagar", ContaPagar(f, "Aluguel", 1500m, "2026-04-15"));
            await CriarContaAsync(client, "/api/v1/contas-pagar", ContaPagar(f, "Sofá parcelado", 600m, "2026-04-20", parcelas: 3));
            await CriarContaAsync(client, "/api/v1/contas-pagar", ContaPagar(f, "Compra no cartão", 80m, "2026-04-25", cartaoId: f.CartaoId));

            var casos = new (string Api, object Mcp)[]
            {
                ($"dataVencimentoInicial=2026-04-01&dataVencimentoFinal=2026-04-30&{StatusSemCancelada}",
                    new { mes = 4, ano = 2026, limite = 1000 }),
                // Busca sem diferenciar maiúsculas (regra da tela).
                ($"dataVencimentoInicial=2026-04-01&dataVencimentoFinal=2026-04-30&descricao=LUZ&{StatusSemCancelada}",
                    new { mes = 4, ano = 2026, descricao = "LUZ", limite = 1000 }),
                ($"dataVencimentoInicial=2026-04-01&dataVencimentoFinal=2026-04-30&ehParcelado=true&{StatusSemCancelada}",
                    new { mes = 4, ano = 2026, parcelado = true, limite = 1000 }),
                // Sem período: padrão da tela (todos os vencimentos, Pendente+Vencida).
                (StatusSemCancelada, new { limite = 1000 }),
                // Todos os status: compra de cartão só entra por EM_FATURA, ordenação por valor desc.
                ($"dataVencimentoInicial=2026-04-01&dataVencimentoFinal=2026-04-30&sortBy=valorLiquido&sortDirection=Desc&{TodosMenosCancelada}",
                    new { mes = 4, ano = 2026, statuses = new[] { "pendente", "vencida", "parcial", "liquidada", "em_fatura", "futuro" }, ordenarPor = "valorLiquido", direcao = "desc", limite = 1000 }),
                ($"dataVencimentoInicial=2026-04-01&dataVencimentoFinal=2026-04-30&valorMinimo=100&valorMaximo=1000&{StatusSemCancelada}",
                    new { mes = 4, ano = 2026, valorMinimo = 100, valorMaximo = 1000, limite = 1000 }),
            };

            foreach (var (api, mcp) in casos)
            {
                var tela = JsonNode.Parse(await client.GetStringAsync($"/api/v1/contas-pagar?pageSize=1000&{api}"))!;
                var agente = await ChamarAsync(scope.ServiceProvider, "buscar_contas_a_pagar", mcp);

                agente["contas"]!.AsArray().Select(x => x!["id"]!.GetValue<Guid>())
                    .Should().Equal(tela["items"]!.AsArray().Select(x => x!["id"]!.GetValue<Guid>()), api);
                agente["totalRegistros"]!.GetValue<int>().Should().Be(tela["totalItems"]!.GetValue<int>(), api);
                agente["totalValor"]!.GetValue<decimal>().Should().Be(tela["summary"]!["valorTotal"]!.GetValue<decimal>(), api);
            }

            var resumoMcp = (await ChamarAsync(scope.ServiceProvider, "buscar_contas_a_pagar", new { }))["resumo"]!;
            var resumoTela = JsonNode.Parse(await client.GetStringAsync($"/api/v1/contas-pagar?{StatusSemCancelada}"))!["summary"]!;
            foreach (var campo in new[] { "totalPendente", "totalVencido", "totalVencendoHoje", "totalLiquidado" })
                resumoMcp[campo[..1].ToUpperInvariant() + campo[1..]]!.GetValue<decimal>().Should().Be(resumoTela[campo]!.GetValue<decimal>(), campo);

            var luz = await ChamarAsync(scope.ServiceProvider, "buscar_contas_a_pagar", new { mes = 4, ano = 2026, descricao = "luz" });
            luz["contas"]!.AsArray().Should().ContainSingle().Which!["descricao"]!.GetValue<string>().Should().Be("Conta de Luz");
        }
    }

    [Fact]
    public async Task ContasAReceber_MesmosFiltros_MesmosItensETotais()
    {
        var (scope, f) = await PrepararAsync();
        await using (scope)
        {
            using var client = Factory.CreateClient();
            foreach (var (descricao, valor) in new[] { ("Salário", 5000m), ("Freela", 800m) })
                await CriarContaAsync(client, "/api/v1/contas-receber", new
                {
                    dataEmissao = "2026-04-01",
                    pagadorId = f.PagadorId,
                    recebedorId = f.MembroId,
                    dataVencimento = "2026-04-05",
                    formaPagamentoId = f.FormaPagamentoManualId,
                    valorOriginal = valor,
                    valorDesconto = 0m,
                    valorJuros = 0m,
                    valorMulta = 0m,
                    quantidadeParcelas = 1,
                    descricao,
                    rateios = new[] { new { contaGerencialId = f.ContaGerencialReceitaId, valor } }
                });

            var tela = JsonNode.Parse(await client.GetStringAsync(
                $"/api/v1/contas-receber?pageSize=1000&dataVencimentoInicial=2026-04-01&dataVencimentoFinal=2026-04-30&valorMinimo=1000&{StatusSemCancelada}"))!;
            var agente = await ChamarAsync(scope.ServiceProvider, "buscar_contas_a_receber", new { mes = 4, ano = 2026, valorMinimo = 1000 });

            Ids(agente["contas"]).Should().BeEquivalentTo(Ids(tela["items"]));
            agente["totalValor"]!.GetValue<decimal>().Should().Be(tela["summary"]!["valorTotal"]!.GetValue<decimal>()).And.Be(5000m);
        }
    }

    [Fact]
    public async Task MovimentacoesETransferencias_MesmosItensETotaisDaTela()
    {
        var (scope, f) = await PrepararAsync();
        await using (scope)
        {
            using var client = Factory.CreateClient();
            var contaId = await CriarContaAsync(client, "/api/v1/contas-pagar", ContaPagar(f, "Mercado", 300m, "2026-04-10"));
            (await client.PostAsJsonAsync($"/api/v1/contas-pagar/{contaId}/liquidar", new
            {
                dataLiquidacao = "2026-04-10",
                contaBancariaId = f.ContaBancariaId,
                valorLiquidacao = 300m,
                atualizarValorConta = true
            })).EnsureSuccessStatusCode();

            var destino = await CriarContaAsync(client, "/api/v1/contas-bancarias", new
            {
                nome = "Poupança",
                banco = "Banco Exemplo",
                tipoConta = "Poupanca",
                saldoInicial = 0m,
                dataSaldoInicial = "2026-04-01",
                ativo = true
            });
            (await client.PostAsJsonAsync("/api/v1/transferencias", new
            {
                contaBancariaOrigemId = f.ContaBancariaId,
                contaBancariaDestinoId = destino,
                valor = 200m,
                dataTransferencia = "2026-04-12",
                descricao = "Reserva"
            })).StatusCode.Should().Be(HttpStatusCode.Created);

            var tela = JsonNode.Parse(await client.GetStringAsync(
                "/api/v1/movimentacoes?pageSize=1000&dataInicial=2026-04-01&dataFinal=2026-04-30&sortBy=dataMovimentacao&sortDirection=Desc"))!;
            var agente = await ChamarAsync(scope.ServiceProvider, "buscar_movimentacoes", new { mes = 4, ano = 2026, limite = 1000 });

            Ids(agente["movimentacoes"]).Should().BeEquivalentTo(Ids(tela["items"]));
            agente["movimentacoes"]!.AsArray().Select(x => x!["id"]!.GetValue<Guid>())
                .Should().Equal(tela["items"]!.AsArray().Select(x => x!["id"]!.GetValue<Guid>()), "mesma ordenação");
            agente["totalEntradas"]!.GetValue<decimal>().Should().Be(tela["summary"]!["totalEntradas"]!.GetValue<decimal>());
            agente["totalSaidas"]!.GetValue<decimal>().Should().Be(tela["summary"]!["totalSaidas"]!.GetValue<decimal>())
                .And.Be(300m, "transferência entre contas não é saída (regra do extrato)");

            var transfTela = JsonNode.Parse(await client.GetStringAsync(
                $"/api/v1/transferencias?pageSize=1000&cancelada=false&contaBancariaId={destino}&search=reser"))!;
            var transfAgente = await ChamarAsync(scope.ServiceProvider, "buscar_transferencias",
                new { contaBancariaId = destino, busca = "RESER", limite = 1000 });
            Ids(transfAgente["transferencias"]).Should().BeEquivalentTo(Ids(transfTela["items"])).And.HaveCount(1);
            transfAgente["totalTransferido"]!.GetValue<decimal>().Should().Be(transfTela["totalTransferido"]!.GetValue<decimal>()).And.Be(200m);
        }
    }
}
