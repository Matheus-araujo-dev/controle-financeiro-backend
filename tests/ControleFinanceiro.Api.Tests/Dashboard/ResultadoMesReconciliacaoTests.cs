using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ControleFinanceiro.Api.Tests.Financeiro;
using ControleFinanceiro.Api.Tests.FinanceAI.Agente;
using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Domain.Financeiro;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ControleFinanceiro.Api.Tests.Dashboard;

/// <summary>
/// Reconciliação do resultado do mês: widget Receitas vs Despesas (comparativo-mensal) = gerar_relatorio =
/// buscar_dashboard resultado_mes = comparar_meses = composição (drill-down) = soma dos lançamentos pela regra,
/// centavo a centavo, num mês fechado com item de cartão + conta da fatura paga, transferência, reembolso,
/// cancelada, liquidação parcial e conta emitida no mês mas vencendo no seguinte.
/// </summary>
public sealed class ResultadoMesReconciliacaoTests(CustomWebApplicationFactory factory) : AgenteTestBase(factory)
{
    private static readonly DateOnly MesFechado =
        new DateOnly(DatasNegocio.Hoje.Year, DatasNegocio.Hoje.Month, 1).AddMonths(-1);
    private static string Competencia => MesFechado.ToString("yyyy-MM", CultureInfo.InvariantCulture);
    private static string Dia(int d) => MesFechado.AddDays(d - 1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    private sealed record IdPayload(Guid Id);

    [Fact]
    public async Task MesFechado_TodasAsConsultasFechamComASomaDosLancamentosPelaRegra()
    {
        var (scope, f) = await PrepararAsync();
        await using (scope)
        {
            using var client = Factory.CreateClient();

            // Despesa comum, liquidada parcialmente: entra pelo valor líquido (123,45).
            var parcial = await PagarAsync(client, f, Dia(1), Dia(10), 123.45m, "Mercado");
            (await client.PostAsJsonAsync($"/api/v1/contas-pagar/{parcial}/liquidar", new
            {
                dataLiquidacao = Dia(10), contaBancariaId = f.ContaBancariaId,
                valorLiquidacao = 40m, atualizarValorConta = false, cancelarValorRestante = false
            })).EnsureSuccessStatusCode();

            // Emitida no mês anterior, vence no mês: entra (vencimento manda).
            await PagarAsync(client, f, MesFechado.AddMonths(-1).ToString("yyyy-MM-dd"), Dia(5), 10.10m, "Internet");

            // Emitida no mês, vence no seguinte: NÃO entra (era o que inflava o comparativo).
            await ReceberAsync(client, f, Dia(2), MesFechado.AddMonths(1).AddDays(4).ToString("yyyy-MM-dd"), 999.99m, "Salário seguinte");

            // Cancelada: fora.
            var cancelada = await PagarAsync(client, f, Dia(1), Dia(12), 77.77m, "Cancelada");
            (await client.PostAsJsonAsync($"/api/v1/contas-pagar/{cancelada}/cancelar", new { })).EnsureSuccessStatusCode();

            // Receita do mês.
            await ReceberAsync(client, f, Dia(1), Dia(15), 1000.01m, "Salário");

            // Compra no cartão (300,33) + conta consolidada da fatura paga: a compra conta uma vez, a fatura não.
            var compra = await client.PostAsJsonAsync("/api/v1/contas-pagar", new
            {
                dataEmissao = Dia(2), dataVencimento = Dia(20),
                pagadorId = f.MembroId, recebedorId = f.RecebedorId,
                formaPagamentoId = f.FormaPagamentoCartaoId, cartaoId = f.CartaoId,
                valorOriginal = 300.33m, quantidadeParcelas = 1, descricao = "Compra no cartão",
                rateios = new[] { new { contaGerencialId = f.ContaGerencialDespesaId, valor = 300.33m } }
            });
            compra.StatusCode.Should().Be(HttpStatusCode.Created, await compra.Content.ReadAsStringAsync());
            await using (var s = NovoEscopo())
            {
                var db = s.ServiceProvider.GetRequiredService<IAppDbContext>();
                var cartao = await db.Cartoes.SingleAsync(c => c.Id == f.CartaoId);
                cartao.Atualizar(cartao.Nome, cartao.Bandeira, cartao.NumeroFinal, cartao.DiaFechamentoFatura, cartao.DiaVencimentoFatura,
                    f.ContaBancariaId, 5000m, true, recebedorPadraoFaturaId: f.RecebedorId, formaPagamentoPadraoFaturaId: f.FormaPagamentoManualId);
                await db.SaveChangesAsync(CancellationToken.None);
            }
            Guid faturaId;
            await using (var s = NovoEscopo())
                faturaId = await s.ServiceProvider.GetRequiredService<IAppDbContext>().FaturasCartao.Select(x => x.Id).SingleAsync();
            (await client.PostAsync($"/api/v1/faturas/{faturaId}/fechar", null)).EnsureSuccessStatusCode();
            var pagar = await client.PostAsJsonAsync($"/api/v1/faturas/{faturaId}/pagar",
                new { dataPagamento = Dia(25), contaBancariaPagamentoId = f.ContaBancariaId });
            pagar.StatusCode.Should().Be(HttpStatusCode.OK, await pagar.Content.ReadAsStringAsync());

            // Transferência entre contas: nem receita nem despesa.
            var outra = await client.CriarContaBancariaAsync("Poupança", saldoInicial: 0m);
            (await client.PostAsJsonAsync("/api/v1/transferencias", new
            {
                contaBancariaOrigemId = f.ContaBancariaId, contaBancariaDestinoId = outra,
                valor = 555.55m, dataTransferencia = Dia(8), descricao = "Para poupança"
            })).StatusCode.Should().Be(HttpStatusCode.Created);

            // Reembolso: a despesa de origem (80,80) é despesa e o reembolso a receber (80,80) é receita.
            var origem = await PagarAsync(client, f, Dia(3), Dia(18), 80.80m, "Presente dividido");
            var reembolso = await client.PostAsJsonAsync("/api/v1/reembolsos/contas-pagar", new
            {
                contaOrigemId = origem, parcelarIgual = true, valorTotal = 80.80m,
                pagadoresIds = new[] { f.PagadorId }, formaPagamentoId = f.FormaPagamentoManualId,
                descricao = "Reembolso presente",
                rateios = new[] { new { contaGerencialId = f.ContaGerencialReceitaId, valor = 80.80m } }
            });
            reembolso.StatusCode.Should().Be(HttpStatusCode.Created, await reembolso.Content.ReadAsStringAsync());

            // Soma dos lançamentos pela regra, calculada à mão a partir do banco.
            decimal receitasEsperadas, despesasEsperadas;
            await using (var s = NovoEscopo())
            {
                var db = s.ServiceProvider.GetRequiredService<IAppDbContext>();
                var fim = MesFechado.AddMonths(1).AddDays(-1);
                despesasEsperadas = (await db.ContasPagar.AsNoTracking()
                        .Where(c => c.DataVencimento >= MesFechado && c.DataVencimento <= fim && c.StatusContaId != StatusConta.CanceladaId)
                        .ToListAsync())
                    .Where(c => c.CartaoId != null || c.FaturaCartaoId == null)
                    .Sum(c => c.ValorLiquido);
                receitasEsperadas = (await db.ContasReceber.AsNoTracking()
                        .Where(c => c.DataVencimento >= MesFechado && c.DataVencimento <= fim && c.StatusContaId != StatusConta.CanceladaId)
                        .ToListAsync())
                    .Sum(c => c.ValorLiquido);
            }
            var reembolsoNoMes = await ReembolsoNoMesAsync();
            despesasEsperadas.Should().Be(123.45m + 10.10m + 300.33m + 80.80m);
            receitasEsperadas.Should().Be(1000.01m + reembolsoNoMes);

            // Widget.
            var comparativo = await client.GetFromJsonAsync<JsonElement>("/api/v1/dashboard/comparativo-mensal?meses=2");
            var item = comparativo.GetProperty("itens").EnumerateArray().Single(x => x.GetProperty("competencia").GetString() == Competencia);
            item.GetProperty("receitas").GetDecimal().Should().Be(receitasEsperadas);
            item.GetProperty("despesas").GetDecimal().Should().Be(despesasEsperadas);
            item.GetProperty("saldo").GetDecimal().Should().Be(receitasEsperadas - despesasEsperadas);

            // Widget da tela (Receitas vs Despesas do mês de referência).
            var tela = await client.GetFromJsonAsync<JsonElement>($"/api/v1/dashboard/resultado-mes?competencia={Competencia}");
            tela.GetProperty("receitas").GetDecimal().Should().Be(receitasEsperadas);
            tela.GetProperty("despesas").GetDecimal().Should().Be(despesasEsperadas);
            tela.GetProperty("saldo").GetDecimal().Should().Be(receitasEsperadas - despesasEsperadas);

            // Drill-down: itens somam exatamente o total exibido.
            foreach (var (tipo, esperado) in new[] { ("receitas", receitasEsperadas), ("despesas", despesasEsperadas) })
            {
                var comp = await client.GetFromJsonAsync<JsonElement>($"/api/v1/dashboard/resultado-mes/composicao?competencia={Competencia}&tipo={tipo}");
                comp.GetProperty("total").GetDecimal().Should().Be(esperado);
                comp.GetProperty("itens").EnumerateArray().Sum(i => i.GetProperty("valor").GetDecimal()).Should().Be(esperado);
            }

            // MCP.
            await using var mcp = NovoEscopo();
            var relatorio = await ChamarAsync(mcp.ServiceProvider, "gerar_relatorio", new { mes = MesFechado.Month, ano = MesFechado.Year });
            relatorio["resumo"]!["totalReceitas"]!.GetValue<decimal>().Should().Be(receitasEsperadas);
            relatorio["resumo"]!["totalDespesas"]!.GetValue<decimal>().Should().Be(despesasEsperadas);
            relatorio["despesasPorCategoria"]!.AsArray().Sum(c => c!["total"]!.GetValue<decimal>()).Should().Be(despesasEsperadas);

            var resultadoMcp = await ChamarAsync(mcp.ServiceProvider, "buscar_dashboard", new { consulta = "resultado_mes", competencia = Competencia });
            resultadoMcp["receitas"]!.GetValue<decimal>().Should().Be(receitasEsperadas);
            resultadoMcp["despesas"]!.GetValue<decimal>().Should().Be(despesasEsperadas);

            var comparar = await ChamarAsync(mcp.ServiceProvider, "comparar_meses", new
            {
                mes1 = MesFechado.Month, ano1 = MesFechado.Year, mes2 = MesFechado.Month, ano2 = MesFechado.Year
            });
            comparar["periodo1"]!["totalReceitas"]!.GetValue<decimal>().Should().Be(receitasEsperadas);
            comparar["periodo1"]!["totalDespesas"]!.GetValue<decimal>().Should().Be(despesasEsperadas);

            var comparativoMcp = await ChamarAsync(mcp.ServiceProvider, "buscar_dashboard", new { consulta = "comparativo_mensal", meses = 2 });
            comparativoMcp["itens"]!.AsArray().Single(x => x!["competencia"]!.GetValue<string>() == Competencia)!["despesas"]!
                .GetValue<decimal>().Should().Be(despesasEsperadas);

            var composicaoMcp = await ChamarAsync(mcp.ServiceProvider, "buscar_dashboard", new { consulta = "resultado_mes_composicao", competencia = Competencia, tipo = "Despesa" });
            composicaoMcp["total"]!.GetValue<decimal>().Should().Be(despesasEsperadas);
        }
    }

    [Fact]
    public async Task CategoriasOrcamentoEDre_UsamVencimento_EFechamComOResultadoDoMes()
    {
        var (scope, f) = await PrepararAsync();
        await using (scope)
        {
            using var client = Factory.CreateClient();
            var mesSeguinte = MesFechado.AddMonths(1);
            var mesAnterior = MesFechado.AddMonths(-1);

            // Emitida no mês anterior, vence no mês: entra.
            await PagarAsync(client, f, mesAnterior.ToString("yyyy-MM-dd"), Dia(5), 10.10m, "Internet");
            // Emitida e vencendo no mês: entra.
            await PagarAsync(client, f, Dia(2), Dia(9), 200.02m, "Mercado");
            // Emitida no mês, vence no seguinte: NÃO entra.
            await PagarAsync(client, f, Dia(3), mesSeguinte.AddDays(2).ToString("yyyy-MM-dd"), 999.99m, "Vence depois");
            // Cancelada: fora.
            var cancelada = await PagarAsync(client, f, Dia(1), Dia(12), 77.77m, "Cancelada");
            (await client.PostAsJsonAsync($"/api/v1/contas-pagar/{cancelada}/cancelar", new { })).EnsureSuccessStatusCode();
            // Receitas: uma no mês, outra emitida no mês vencendo no seguinte.
            await ReceberAsync(client, f, Dia(1), Dia(15), 1000.01m, "Salário");
            await ReceberAsync(client, f, Dia(2), mesSeguinte.AddDays(4).ToString("yyyy-MM-dd"), 500.05m, "Salário seguinte");

            (await client.PutAsJsonAsync("/api/v1/orcamentos/metas",
                new { contaGerencialId = f.ContaGerencialDespesaId, competencia = Competencia, valorMeta = 1000m })).EnsureSuccessStatusCode();

            var resultado = await client.GetFromJsonAsync<JsonElement>($"/api/v1/dashboard/resultado-mes?competencia={Competencia}");
            var despesas = resultado.GetProperty("despesas").GetDecimal();
            var receitas = resultado.GetProperty("receitas").GetDecimal();
            despesas.Should().Be(10.10m + 200.02m);
            receitas.Should().Be(1000.01m);

            // Despesas por categoria (contas-gerenciais/resumo) = resultado do mês.
            var resumo = await client.GetFromJsonAsync<JsonElement>($"/api/v1/dashboard/contas-gerenciais/resumo?mesReferencia={Competencia}");
            resumo.GetProperty("totalDespesas").GetDecimal().Should().Be(despesas);
            resumo.GetProperty("totalReceitas").GetDecimal().Should().Be(receitas);

            // Cada total por categoria tem a lista de lançamentos que o compõe.
            foreach (var item in resumo.GetProperty("itens").EnumerateArray())
            {
                var id = item.GetProperty("contaGerencialId").GetGuid();
                var tipo = item.GetProperty("tipo").GetString();
                var lanc = await client.GetFromJsonAsync<JsonElement>(
                    $"/api/v1/dashboard/contas-gerenciais/lancamentos?mesReferencia={Competencia}&tipo={tipo}&contaGerencialId={id}");
                lanc.GetProperty("itens").EnumerateArray().Sum(i => i.GetProperty("valorRateio").GetDecimal())
                    .Should().Be(item.GetProperty("valorTotal").GetDecimal());
                lanc.GetProperty("itens").EnumerateArray().Should().OnlyContain(i =>
                    DateOnly.Parse(i.GetProperty("dataVencimento").GetString()!, CultureInfo.InvariantCulture).Month == MesFechado.Month);
            }

            // DRE.
            var dre = await client.GetFromJsonAsync<JsonElement>($"/api/v1/relatorios/dre?mesReferencia={Competencia}");
            dre.GetProperty("baseData").GetString().Should().Be("vencimento");
            dre.GetProperty("totalDespesas").GetDecimal().Should().Be(despesas);
            dre.GetProperty("totalReceitas").GetDecimal().Should().Be(receitas);
            dre.GetProperty("resultado").GetDecimal().Should().Be(receitas - despesas);

            // Orçamento (tela/API).
            var orc = await client.GetFromJsonAsync<JsonElement>($"/api/v1/orcamentos?competencia={Competencia}");
            orc.GetProperty("itens").EnumerateArray()
                .Single(i => i.GetProperty("contaGerencialId").GetGuid() == f.ContaGerencialDespesaId)
                .GetProperty("valorRealizado").GetDecimal().Should().Be(despesas);

            // MCP: mesmos números.
            await using var mcp = NovoEscopo();
            var dreMcp = await ChamarAsync(mcp.ServiceProvider, "buscar_dashboard", new { consulta = "dre", competencia = Competencia });
            dreMcp["totalDespesas"]!.GetValue<decimal>().Should().Be(despesas);
            dreMcp["totalReceitas"]!.GetValue<decimal>().Should().Be(receitas);
            var resumoMcp = await ChamarAsync(mcp.ServiceProvider, "buscar_dashboard", new { consulta = "contas_gerenciais_resumo", competencia = Competencia });
            resumoMcp["totalDespesas"]!.GetValue<decimal>().Should().Be(despesas);
            var metasMcp = await ChamarAsync(mcp.ServiceProvider, "buscar_metas_orcamento", new { competencia = Competencia });
            metasMcp["baseDeData"]!.GetValue<string>().Should().Be("vencimento");
            metasMcp["metas"]!.AsArray()
                .Single(m => m!["contaGerencialId"]!.GetValue<Guid>() == f.ContaGerencialDespesaId)!["gastoReal"]!
                .GetValue<decimal>().Should().Be(despesas);
        }
    }

    [Fact]
    public async Task Composicao_ParametrosInvalidos_DeveRetornar400()
    {
        using var client = Factory.CreateClient();
        (await client.GetAsync("/api/v1/dashboard/resultado-mes/composicao?competencia=2026-13&tipo=despesas")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await client.GetAsync("/api/v1/dashboard/resultado-mes/composicao?competencia=2026-12&tipo=outros")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await client.GetAsync("/api/v1/dashboard/resultado-mes/composicao?tipo=despesas")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await client.GetAsync("/api/v1/dashboard/resultado-mes?competencia=x")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await client.GetAsync("/api/v1/dashboard/resultado-mes")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    private async Task<decimal> ReembolsoNoMesAsync()
    {
        await using var s = NovoEscopo();
        var db = s.ServiceProvider.GetRequiredService<IAppDbContext>();
        var fim = MesFechado.AddMonths(1).AddDays(-1);
        return (await db.ContasReceber.AsNoTracking()
                .Where(c => c.ContaVinculadaId != null && c.StatusContaId != StatusConta.CanceladaId)
                .ToListAsync())
            .Where(c => c.DataVencimento >= MesFechado && c.DataVencimento <= fim)
            .Sum(c => c.ValorLiquido);
    }

    private static async Task<Guid> PagarAsync(HttpClient client, FinancialFixtureSeed.FixtureIds f, string emissao, string vencimento, decimal valor, string descricao)
    {
        var resp = await client.PostAsJsonAsync("/api/v1/contas-pagar", new
        {
            dataEmissao = emissao, pagadorId = f.MembroId, recebedorId = f.RecebedorId, dataVencimento = vencimento,
            formaPagamentoId = f.FormaPagamentoManualId, valorOriginal = valor, quantidadeParcelas = 1, descricao,
            rateios = new[] { new { contaGerencialId = f.ContaGerencialDespesaId, valor } }
        });
        resp.StatusCode.Should().Be(HttpStatusCode.Created, await resp.Content.ReadAsStringAsync());
        return (await resp.Content.ReadFromJsonAsync<IdPayload>())!.Id;
    }

    private static async Task ReceberAsync(HttpClient client, FinancialFixtureSeed.FixtureIds f, string emissao, string vencimento, decimal valor, string descricao)
    {
        var resp = await client.PostAsJsonAsync("/api/v1/contas-receber", new
        {
            dataEmissao = emissao, recebedorId = f.MembroId, pagadorId = f.PagadorId, dataVencimento = vencimento,
            formaPagamentoId = f.FormaPagamentoManualId, valorOriginal = valor, quantidadeParcelas = 1, descricao,
            rateios = new[] { new { contaGerencialId = f.ContaGerencialReceitaId, valor } }
        });
        resp.StatusCode.Should().Be(HttpStatusCode.Created, await resp.Content.ReadAsStringAsync());
    }
}
