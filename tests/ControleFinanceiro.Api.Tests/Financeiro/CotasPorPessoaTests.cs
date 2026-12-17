using System.Net;
using System.Text.Json.Nodes;
using ControleFinanceiro.Api.Configuration;
using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Application.FinanceAI.Tools;
using ControleFinanceiro.Contracts.Cadastros.Pessoas;
using ControleFinanceiro.Contracts.Financeiro.Common;
using ControleFinanceiro.Contracts.Financeiro.ContasReceber;
using ControleFinanceiro.Domain.Identidade;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace ControleFinanceiro.Api.Tests.Financeiro;

/// <summary>
/// Agregações por pessoa (resumo financeiro da pessoa e ferramentas do agente por responsável)
/// contam a cota de cada participante numa conta única, não o total no principal.
/// </summary>
public sealed class CotasPorPessoaTests(CustomWebApplicationFactory factory)
    : IClassFixture<CustomWebApplicationFactory>
{
    private static readonly DateOnly Data = new(2026, 4, 5);

    private async Task<FinancialFixtureSeed.FixtureIds> PrepararAsync(HttpClient client)
    {
        await factory.ResetDatabaseAsync();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        await client.CriarContaPagarAsync(ApiTestClient.NovaContaPagar(fixture, 100m, Data, Data, "Conta dividida",
            pagadorId: fixture.PagadorId) with
        {
            PagadoresAdicionaisIds = [fixture.PagadorId, fixture.MembroId],
            ValoresPorPagador = [70m, 30m],
            ModoDivisao = ModoDivisaoConta.ContaUnica
        });
        await client.CriarContaPagarAsync(ApiTestClient.NovaContaPagar(fixture, 10m, Data, Data, "Simples", pagadorId: fixture.MembroId));
        var receita = new CriarContaReceberRequest(null, Data, fixture.RecebedorId, fixture.PagadorId, Data,
            fixture.FormaPagamentoManualId, null, null, null, 50m, 0m, 0m, 0m, 1, "Receita dividida", null,
            [new RateioRequest(fixture.ContaGerencialReceitaId, 50m)], null,
            PagadoresAdicionaisIds: [fixture.PagadorId, fixture.MembroId], ModoDivisao: ModoDivisaoConta.ContaUnica);
        (await client.EnviarAsync("/api/v1/contas-receber", receita)).StatusCode.Should().Be(HttpStatusCode.Created);
        return fixture;
    }

    [Fact]
    public async Task ResumoFinanceiroDaPessoa_ContaUnica_ContaACotaDoParticipante()
    {
        using var client = factory.CreateClient();
        var fixture = await PrepararAsync(client);

        var membro = await client.ObterAsync<PessoaResumoFinanceiroResponse>($"/api/v1/pessoas/{fixture.MembroId}/resumo-financeiro");
        membro.APagar!.Pendente.Should().Be(65m, "30 da cota na despesa, 10 da conta simples e 25 da cota na receita");
        membro.APagar.Quantidade.Should().Be(3);
        membro.TotalAReceberPendente.Should().Be(25m);
        membro.QuantidadeContasReceber.Should().Be(1);
        membro.ContasRecentes.Should().HaveCount(3);
        membro.ContasRecentes.Single(c => c.Descricao == "Conta dividida").Valor.Should().Be(30m);

        var principal = await client.ObterAsync<PessoaResumoFinanceiroResponse>($"/api/v1/pessoas/{fixture.PagadorId}/resumo-financeiro");
        principal.APagar!.Pendente.Should().Be(95m);
        principal.TotalAReceberPendente.Should().Be(25m);

        var fornecedor = await client.ObterAsync<PessoaResumoFinanceiroResponse>($"/api/v1/pessoas/{fixture.RecebedorId}/resumo-financeiro");
        fornecedor.AReceber!.Pendente.Should().Be(160m, "como recebedora (das duas despesas e da receita) a pessoa conta o valor inteiro");
        fornecedor.TotalAPagarPendente.Should().Be(110m);
        fornecedor.ContasRecentes.Should().HaveCount(3);
    }

    [Fact]
    public async Task FerramentasPorResponsavel_ContaUnica_SomamCotas()
    {
        using var client = factory.CreateClient();
        var fixture = await PrepararAsync(client);

        var porMembro = await ExecutarAsync("buscar_gastos_por_membro", new JsonObject { ["mes"] = 4, ["ano"] = 2026 });
        var responsaveis = porMembro["responsaveis"]!.AsArray();
        Total(responsaveis, "membroId", fixture.MembroId).Should().Be(40m);
        Total(responsaveis, "membroId", fixture.PagadorId).Should().Be(70m);
        porMembro["totalGeral"]!.GetValue<decimal>().Should().Be(110m);

        var soMembro = await ExecutarAsync("buscar_gastos_por_membro", new JsonObject { ["mes"] = 4, ["ano"] = 2026, ["membroId"] = fixture.MembroId.ToString() });
        soMembro["totalGeral"]!.GetValue<decimal>().Should().Be(40m);

        var dashboard = await ExecutarAsync("buscar_dashboard", new JsonObject { ["consulta"] = "responsaveis_resumo", ["competencia"] = "2026-04" });
        dashboard.ToJsonString().Should().Contain(fixture.MembroId.ToString());
        dashboard["itens"]!.AsArray().Single(x => x!["responsavelId"]?.GetValue<string>() == fixture.MembroId.ToString())!["totalDespesas"]!
            .GetValue<decimal>().Should().Be(40m);

        var relatorio = await ExecutarAsync("gerar_relatorio", new JsonObject { ["mes"] = 4, ["ano"] = 2026 });
        relatorio["despesasPorResponsavel"]!.AsArray()
            .Single(x => x!["responsavel"]!.GetValue<string>() == "Membro Fase 3")!["total"]!.GetValue<decimal>().Should().Be(40m);
    }

    private static decimal Total(JsonArray itens, string campo, Guid pessoaId) =>
        itens.Single(x => x![campo]?.GetValue<string>() == pessoaId.ToString())!["total"]!.GetValue<decimal>();

    private async Task<JsonNode> ExecutarAsync(string ferramenta, JsonObject argumentos)
    {
        await using var scope = factory.Services.CreateWorkspaceAsyncScope();
        var familiaId = factory.Services.GetRequiredService<IOptions<AuthOptions>>().Value.DevelopmentFamiliaId;
        var tool = scope.ServiceProvider.GetServices<IFinanceTool>().Single(t => t.Name == ferramenta);
        var saida = await tool.ExecuteAsync(argumentos.ToJsonString(), new ToolContext(familiaId, Guid.Empty, PapelFamilia.Administrador, "Família"), CancellationToken.None);
        return JsonNode.Parse(saida)!;
    }
}
