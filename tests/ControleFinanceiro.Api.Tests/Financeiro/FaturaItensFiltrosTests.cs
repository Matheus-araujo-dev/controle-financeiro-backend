using System.Net.Http.Json;
using System.Text.Json;
using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Application.FinanceAI.Tools;
using ControleFinanceiro.Domain.Identidade;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;

namespace ControleFinanceiro.Api.Tests.Financeiro;

/// <summary>Filtros da tela de itens da fatura (e paridade com o MCP buscar_faturas_cartao).</summary>
public sealed class FaturaItensFiltrosTests(CustomWebApplicationFactory factory)
    : IClassFixture<CustomWebApplicationFactory>
{
    private static DateOnly MesAtual => new(DatasNegocio.Hoje.Year, DatasNegocio.Hoje.Month, 1);

    private static object Compra(FinancialFixtureSeed.FixtureIds f, string descricao, decimal valor, int dia,
        int parcelas = 1, bool recorrente = false, Guid? pagadorId = null) => new
    {
        dataEmissao = MesAtual.AddDays(dia - 1), dataCompra = MesAtual.AddDays(dia - 1),
        dataVencimento = MesAtual.AddDays(dia - 1), recebedorId = f.RecebedorId, pagadorId = pagadorId ?? (recorrente ? f.MembroId : (Guid?)null),
        formaPagamentoId = f.FormaPagamentoCartaoId, cartaoId = f.CartaoId,
        valorOriginal = valor, quantidadeParcelas = parcelas, descricao,
        rateios = new[] { new { contaGerencialId = f.ContaGerencialDespesaId, valor } },
        recorrencia = recorrente ? new {
            tipoPeriodicidade = "Mensal", tipoDia = "DiaFixo", diaOrdemMensal = dia,
            dataInicio = MesAtual.AddDays(dia - 1), permiteEdicaoOcorrenciaIndividual = true
        } : null
    };

    private sealed record Cenario(HttpClient Client, FinancialFixtureSeed.FixtureIds F, Guid FaturaId,
        Guid Assinatura, Guid Cafe, Guid Notebook);

    private async Task<Cenario> MontarAsync()
    {
        await factory.ResetDatabaseAsync();
        var client = factory.CreateClient();
        var f = await FinancialFixtureSeed.CreateAsync(client);
        async Task<Guid> Criar(object payload)
        {
            var r = await client.PostAsJsonAsync("/api/v1/contas-pagar", payload);
            r.EnsureSuccessStatusCode();
            return (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        }

        var assinatura = await Criar(Compra(f, "Assinatura streaming", 40m, 3, recorrente: true));
        var cafe = await Criar(Compra(f, "Café da manhã", 15m, 4, pagadorId: f.PagadorId));
        var notebook = await Criar(Compra(f, "Notebook novo", 300m, 6, parcelas: 3, pagadorId: f.PagadorId));

        var faturas = await client.GetFromJsonAsync<JsonElement>("/api/v1/faturas?pageSize=50");
        foreach (var fatura in faturas.GetProperty("items").EnumerateArray())
        {
            var id = fatura.GetProperty("id").GetGuid();
            var itens = await Itens(client, id, "");
            if (itens.Any(i => i.GetProperty("contaPagarId").GetGuid() == cafe))
                return new Cenario(client, f, id, assinatura, cafe, notebook);
        }
        throw new InvalidOperationException("Fatura do mês não encontrada.");
    }

    private static async Task<List<JsonElement>> Itens(HttpClient client, Guid faturaId, string filtro)
    {
        var resp = await client.GetFromJsonAsync<JsonElement>($"/api/v1/faturas/{faturaId}/itens?pageSize=100{filtro}");
        return resp.GetProperty("items").EnumerateArray().ToList();
    }

    private static IEnumerable<string> Descricoes(IEnumerable<JsonElement> itens) =>
        itens.Select(i => i.GetProperty("descricao").GetString()!);

    [Fact]
    public async Task Filtros_DeItensDaFatura_AplicamCadaCriterio()
    {
        var c = await MontarAsync();
        var todos = await Itens(c.Client, c.FaturaId, "");
        Descricoes(todos).Should().Contain(["Assinatura streaming", "Café da manhã"]);
        var notebook = todos.Single(i => i.GetProperty("contaPagarId").GetGuid() == c.Notebook);
        var dataNotebook = notebook.GetProperty("dataCompra").GetString();

        Descricoes(await Itens(c.Client, c.FaturaId, "&descricao=CAFE")).Should().Equal("Café da manhã");
        Descricoes(await Itens(c.Client, c.FaturaId, "&ehRecorrente=true")).Should().Equal("Assinatura streaming");
        Descricoes(await Itens(c.Client, c.FaturaId, "&ehRecorrente=false")).Should().NotContain("Assinatura streaming");
        Descricoes(await Itens(c.Client, c.FaturaId, "&parcelado=true")).Should().OnlyContain(d => d.StartsWith("Notebook"));
        Descricoes(await Itens(c.Client, c.FaturaId, "&parcelado=false")).Should().BeEquivalentTo("Assinatura streaming", "Café da manhã");
        Descricoes(await Itens(c.Client, c.FaturaId, "&valorMinimo=20&valorMaximo=50")).Should().Equal("Assinatura streaming");
        Descricoes(await Itens(c.Client, c.FaturaId, $"&pagadorIds={c.F.PagadorId}")).Should().NotContain("Assinatura streaming");
        (await Itens(c.Client, c.FaturaId, $"&recebedorIds={Guid.NewGuid()}")).Should().BeEmpty();
        (await Itens(c.Client, c.FaturaId, $"&recebedorIds={c.F.RecebedorId}")).Should().HaveCount(todos.Count);
        Descricoes(await Itens(c.Client, c.FaturaId, $"&dataInicial={dataNotebook}&dataFinal={dataNotebook}"))
            .Should().OnlyContain(d => d.StartsWith("Notebook"));
        (await Itens(c.Client, c.FaturaId, "&gerouReembolso=true")).Should().BeEmpty();
        (await Itens(c.Client, c.FaturaId, "&gerouReembolso=false")).Should().HaveCount(todos.Count);
    }

    [Fact]
    public async Task Itens_InformamSeACompraERecorrente()
    {
        var c = await MontarAsync();
        var todos = await Itens(c.Client, c.FaturaId, "");
        todos.Single(i => i.GetProperty("contaPagarId").GetGuid() == c.Assinatura)
            .GetProperty("ehRecorrente").GetBoolean().Should().BeTrue();
        todos.Single(i => i.GetProperty("contaPagarId").GetGuid() == c.Cafe)
            .GetProperty("ehRecorrente").GetBoolean().Should().BeFalse();
    }

    [Fact]
    public async Task Mcp_BuscarFaturasCartao_AceitaOsMesmosFiltrosEInformaRecorrente()
    {
        var c = await MontarAsync();
        var fatura = await c.Client.GetFromJsonAsync<JsonElement>($"/api/v1/faturas/{c.FaturaId}");
        var competencia = fatura.GetProperty("competencia").GetString()!;
        var (ano, mes) = (int.Parse(competencia[..4]), int.Parse(competencia[5..]));

        var recorrentes = await ExecutarAsync(
            $$"""{"mes":{{mes}},"ano":{{ano}},"incluirLancamentos":true,"recorrente":true}""");
        var lanc = recorrentes.GetProperty("lancamentos").EnumerateArray().ToList();
        lanc.Should().ContainSingle(recorrentes.ToString());
        lanc[0].GetProperty("id").GetGuid().Should().Be(c.Assinatura);
        lanc[0].GetProperty("ehRecorrente").GetBoolean().Should().BeTrue();

        var filtrado = await ExecutarAsync(
            $$"""{"mes":{{mes}},"ano":{{ano}},"incluirLancamentos":true,"descricao":"cafe","parcelado":false,"gerouReembolso":false,"valorMinimo":10,"valorMaximo":20,"pagadorIds":["{{c.F.PagadorId}}"],"recebedorIds":["{{c.F.RecebedorId}}"]}""");
        filtrado.GetProperty("lancamentos").EnumerateArray().Select(l => l.GetProperty("id").GetGuid())
            .Should().Equal(c.Cafe);
    }

    private async Task<JsonElement> ExecutarAsync(string input)
    {
        await using var scope = factory.Services.CreateWorkspaceAsyncScope();
        var tool = scope.ServiceProvider.GetServices<IFinanceTool>().Single(t => t.Name == "buscar_faturas_cartao");
        var contexto = new ToolContext(Guid.NewGuid(), Guid.NewGuid(), PapelFamilia.Administrador, "Família Teste");
        var json = await tool.ExecuteAsync(input, contexto, CancellationToken.None);
        return JsonDocument.Parse(json).RootElement.Clone();
    }
}
