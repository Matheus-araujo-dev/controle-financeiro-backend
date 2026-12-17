using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using ControleFinanceiro.Api.Configuration;
using ControleFinanceiro.Api.Tests.Financeiro;
using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.Financeiro.Status;
using ControleFinanceiro.Application.FinanceAI.Tools;
using ControleFinanceiro.Domain.Conciliacao;
using ControleFinanceiro.Domain.Financeiro;
using ControleFinanceiro.Domain.Identidade;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace ControleFinanceiro.Api.Tests.FinanceAI;

/// <summary>Números que as ferramentas do agente mostram (LOG-13, LOG-14, LOG-15, LOG-17, LOG-24).</summary>
public sealed class FerramentasAgenteNumerosTests(CustomWebApplicationFactory factory) : IClassFixture<CustomWebApplicationFactory>
{
    [Fact]
    public async Task Ferramentas_IgnoramCanceladasEConsideramVencidasEPagador()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        var hoje = DatasNegocio.Hoje;
        var ontem = hoje.AddDays(-1);

        await CriarContaPagarAsync(client, fixture, hoje, 100m, "Aberta");
        var cancelada = await CriarContaPagarAsync(client, fixture, hoje, 2000m, "Cancelada");
        (await client.PostAsJsonAsync($"/api/v1/contas-pagar/{cancelada}/cancelar", new { })).EnsureSuccessStatusCode();
        await CriarContaPagarAsync(client, fixture, ontem, 50m, "Atrasada");

        await using (var scope = factory.Services.CreateWorkspaceAsyncScope())
            await scope.ServiceProvider.GetRequiredService<AtualizacaoStatusContasService>().MarcarContasVencidasAsync(CancellationToken.None);

        // LOG-24: liquidar conta cancelada é regra de negócio, não 500.
        var liquidarCancelada = await client.PostAsJsonAsync($"/api/v1/contas-pagar/{cancelada}/liquidar", new
        {
            dataLiquidacao = hoje.ToString("yyyy-MM-dd"),
            contaBancariaId = fixture.ContaBancariaId,
            valorLiquidacao = 2000m,
            atualizarValorConta = true
        });
        ((int)liquidarCancelada.StatusCode).Should().BeInRange(400, 499, await liquidarCancelada.Content.ReadAsStringAsync());

        // LOG-13: categoria e fluxo do dashboard sem a cancelada, iguais à tela (mesmo serviço).
        var comp = hoje.ToString("yyyy-MM");
        var categorias = await ExecutarAsync("buscar_dashboard", new JsonObject { ["consulta"] = "contas_gerenciais_resumo", ["competencia"] = comp });
        var categoriasTela = await client.GetFromJsonAsync<JsonObject>($"/api/v1/dashboard/contas-gerenciais/resumo?mesReferencia={comp}");
        categorias["totalDespesas"]!.GetValue<decimal>().Should().Be(categoriasTela!["totalDespesas"]!.GetValue<decimal>(), categorias.ToJsonString());
        categorias["totalDespesas"]!.GetValue<decimal>().Should().BeLessThan(2000m);
        var fluxo = await ExecutarAsync("buscar_dashboard", new JsonObject { ["consulta"] = "fluxo_caixa", ["competencia"] = comp });
        var fluxoTela = await client.GetFromJsonAsync<JsonObject>($"/api/v1/dashboard/fluxo-caixa?mesReferencia={comp}");
        fluxo["totalSaidas"]!.GetValue<decimal>().Should().Be(fluxoTela!["itens"]!.AsArray().Sum(i => i!["saidasPrevistas"]!.GetValue<decimal>()));
        fluxo["totalSaidas"]!.GetValue<decimal>().Should().BeLessThan(2000m);

        // LOG-14: vencidas contam depois do job; responsáveis são pagadores, não fornecedores.
        var relatorio = await ExecutarAsync("gerar_relatorio", new JsonObject { ["mes"] = ontem.Month, ["ano"] = ontem.Year });
        relatorio["indicadores"]!["contasVencidas"]!.GetValue<int>().Should().Be(1);
        relatorio["indicadores"]!["valorVencido"]!.GetValue<decimal>().Should().Be(50m);
        var responsaveis = relatorio["despesasPorResponsavel"]!.AsArray().Select(r => r!["responsavel"]!.GetValue<string>()).ToList();
        responsaveis.Should().Contain("Cliente Fase 3").And.NotContain("Fornecedor Fase 3");

        // LOG-15: projeção = fluxo de caixa da tela a partir de hoje (mesmo serviço), sem a cancelada.
        var projecao = await ExecutarAsync("projetar_fluxo_caixa", new JsonObject { ["dias"] = 5 });
        var projecaoTela = await client.GetFromJsonAsync<JsonObject>($"/api/v1/dashboard/fluxo-caixa?dataInicial={hoje:yyyy-MM-dd}&dias=5");
        projecao["totalSaidas"]!.GetValue<decimal>().Should().Be(projecaoTela!["itens"]!.AsArray().Sum(i => i!["saidasPrevistas"]!.GetValue<decimal>()));
        projecao["totalSaidas"]!.GetValue<decimal>().Should().Be(100m);
    }

    [Fact]
    public async Task CriarItemConciliacao_FaturaFechada_NaoCadastraRecebedor()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        Guid faturaId, sessaoId, itemId;
        await using (var scope = factory.Services.CreateWorkspaceAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
            var fatura = FaturaCartao.Criar(fixture.CartaoId, "2026-09", new DateOnly(2026, 9, 10), new DateOnly(2026, 9, 20), 33.33m, null);
            fatura.Fechar();
            var item = ItemConciliacao.CriarFatura(new DateOnly(2026, 9, 1), "PADARIA", 33.33m, "chave", 1, 1);
            var sessao = Domain.Conciliacao.Conciliacao.CriarFatura("f.pdf", fatura.Id, "f", [item]);
            db.FaturasCartao.Add(fatura);
            db.Conciliacoes.Add(sessao);
            await db.SaveChangesAsync();
            (faturaId, sessaoId, itemId) = (fatura.Id, sessao.Id, item.Id);
        }

        var resultado = await ExecutarAsync("criar_item_conciliacao", new JsonObject
        {
            ["faturaId"] = faturaId.ToString(),
            ["conciliacaoId"] = sessaoId.ToString(),
            ["itemId"] = itemId.ToString(),
            ["descricao"] = "Pão",
            ["recebedorNome"] = "Padaria Inexistente do Zé",
            ["contaGerencialNome"] = "Despesa Operacional",
            ["formaPagamentoNome"] = "Cartao de credito"
        });

        resultado.ToJsonString().Should().Contain("erro");
        await using var verificacao = factory.Services.CreateWorkspaceAsyncScope();
        (await verificacao.ServiceProvider.GetRequiredService<IAppDbContext>().Pessoas.AnyAsync(p => p.Nome == "Padaria Inexistente do Zé"))
            .Should().BeFalse();
    }

    private async Task<JsonNode> ExecutarAsync(string ferramenta, JsonObject argumentos)
    {
        await using var scope = factory.Services.CreateWorkspaceAsyncScope();
        var familiaId = factory.Services.GetRequiredService<IOptions<AuthOptions>>().Value.DevelopmentFamiliaId;
        var tool = scope.ServiceProvider.GetServices<IFinanceTool>().Single(t => t.Name == ferramenta);
        try
        {
            var saida = await tool.ExecuteAsync(argumentos.ToJsonString(), new ToolContext(familiaId, Guid.Empty, PapelFamilia.Administrador, "Família"), CancellationToken.None);
            return JsonNode.Parse(saida)!;
        }
        catch (Exception ex) when (ex is ControleFinanceiro.Application.Common.Exceptions.ApplicationValidationException or InvalidOperationException)
        {
            // O executor do agente converte essas exceções em erro estruturado para o modelo.
            return new JsonObject { ["erro"] = ex.Message };
        }
    }

    private static async Task<Guid> CriarContaPagarAsync(HttpClient client, FinancialFixtureSeed.FixtureIds fixture, DateOnly vencimento, decimal valor, string descricao)
    {
        var response = await client.PostAsJsonAsync("/api/v1/contas-pagar", new
        {
            dataEmissao = vencimento.AddDays(-5).ToString("yyyy-MM-dd"),
            pagadorId = fixture.PagadorId,
            recebedorId = fixture.RecebedorId,
            dataVencimento = vencimento.ToString("yyyy-MM-dd"),
            formaPagamentoId = fixture.FormaPagamentoManualId,
            valorOriginal = valor,
            valorDesconto = 0m,
            valorJuros = 0m,
            valorMulta = 0m,
            quantidadeParcelas = 1,
            descricao,
            rateios = new[] { new { contaGerencialId = fixture.ContaGerencialDespesaId, valor } }
        });
        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<IdDto>())!.Id;
    }

    private sealed record IdDto(Guid Id);
}
