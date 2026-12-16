using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Api.Tests.Financeiro;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.Conciliacao;
using ControleFinanceiro.Contracts.Conciliacao;
using ControleFinanceiro.Domain.Conciliacao;
using ControleFinanceiro.Domain.Financeiro;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ControleFinanceiro.Api.Tests.FinanceAI.Agente;

/// <summary>
/// Paridade tela/API × MCP na revisão de fatura: a confirmação é UMA operação de servidor
/// (<c>POST …/revisao</c> e <c>processar_revisao_fatura</c>) com a mesma regra de leitura parcial,
/// e a prévia de reembolso por item é o mesmo cálculo nos dois caminhos.
/// </summary>
public sealed class ParidadeRevisaoFaturaTests(CustomWebApplicationFactory factory) : AgenteTestBase(factory)
{
    private sealed record Revisao(Guid FaturaId, Guid SessaoId, Guid[] Itens);

    private int _mes = 8;

    private async Task<Revisao> SemearAsync(FinancialFixtureSeed.FixtureIds f, bool leituraParcial, params decimal[] valores)
    {
        var mes = ++_mes;
        await using var escopo = NovoEscopo();
        var db = escopo.ServiceProvider.GetRequiredService<IAppDbContext>();
        var fatura = FaturaCartao.Criar(f.CartaoId, $"2026-{mes:D2}", new DateOnly(2026, mes, 10), new DateOnly(2026, mes, 20), valores.Sum(), null);
        db.FaturasCartao.Add(fatura);
        var itens = valores.Select((v, i) => ItemConciliacao.CriarFatura(new DateOnly(2026, mes, 1 + i), $"COMPRA {i}", v, $"chave{i}", 1, 1)).ToList();
        var sessao = Conciliacao.CriarFatura("teste.pdf", fatura.Id, $"hash{Guid.NewGuid():N}", itens);
        if (leituraParcial) sessao.MarcarLeituraParcial(10m);
        db.Conciliacoes.Add(sessao);
        await db.SaveChangesAsync();
        return new(fatura.Id, sessao.Id, itens.Select(x => x.Id).ToArray());
    }

    private static string Rota(Revisao r) => $"/api/v1/faturas/{r.FaturaId}/conciliacoes/{r.SessaoId}";

    private async Task<Dictionary<Guid, StatusItemConciliacao>> StatusAsync(Revisao r)
    {
        await using var escopo = NovoEscopo();
        var db = escopo.ServiceProvider.GetRequiredService<IAppDbContext>();
        return await db.ItensConciliacao.AsNoTracking().Where(i => i.ConciliacaoId == r.SessaoId).ToDictionaryAsync(i => i.Id, i => i.StatusItem);
    }

    [Fact]
    public async Task ProcessarRevisao_ApiEMcp_MesmoResultadoEMesmaRegraDeLeituraParcial()
    {
        var (scope, f) = await PrepararAsync();
        await using (scope)
        {
            using var client = Factory.CreateClient();
            var api = await SemearAsync(f, leituraParcial: true, 50m, 30m);
            var mcp = await SemearAsync(f, leituraParcial: true, 50m, 30m);

            // Sem aceite da leitura parcial: recusado nos dois caminhos, com a mesma mensagem, sem gravar.
            var corpoApi = new { itens = api.Itens.Select(i => new { itemId = i, acao = "ignorar" }) };
            var recusaApi = await client.PostAsJsonAsync($"{Rota(api)}/revisao", corpoApi);
            recusaApi.StatusCode.Should().Be(HttpStatusCode.BadRequest);
            (await recusaApi.Content.ReadAsStringAsync()).Should().Contain("leitura parcial");

            var argumentosMcp = new { faturaId = mcp.FaturaId, conciliacaoId = mcp.SessaoId, itens = mcp.Itens.Select(i => new { itemId = i, acao = "ignorar" }) };
            var recusaMcp = await ChamarAsync(scope.ServiceProvider, "processar_revisao_fatura", argumentosMcp);
            recusaMcp.ContainsKey("confirmacao").Should().BeFalse(recusaMcp.ToJsonString());
            recusaMcp["erro"]!.GetValue<string>().Should().Be(RevisaoFaturaAppService.MensagemLeituraParcial);
            (await StatusAsync(api)).Values.Should().OnlyContain(s => s == StatusItemConciliacao.Pendente);
            (await StatusAsync(mcp)).Values.Should().OnlyContain(s => s == StatusItemConciliacao.Pendente);

            // Com aceite: a mesma operação nos dois caminhos.
            var okApi = await client.PostAsJsonAsync($"{Rota(api)}/revisao", new { corpoApi.itens, aceitarLeituraParcial = true });
            okApi.StatusCode.Should().Be(HttpStatusCode.OK, await okApi.Content.ReadAsStringAsync());
            var respostaApi = (await okApi.Content.ReadFromJsonAsync<ProcessarRevisaoFaturaResponse>())!;

            await using var outro = NovoEscopo();
            var comAceite = new { argumentosMcp.faturaId, argumentosMcp.conciliacaoId, argumentosMcp.itens, aceitarLeituraParcial = true };
            var resumo = await ChamarAsync(outro.ServiceProvider, "processar_revisao_fatura", comAceite);
            Status(resumo).Should().Be("aguardando_confirmacao", resumo.ToJsonString());
            (await StatusAsync(mcp)).Values.Should().OnlyContain(s => s == StatusItemConciliacao.Pendente, "a prévia roda em simulação");
            var comCodigo = System.Text.Json.JsonSerializer.SerializeToNode(comAceite)!.AsObject();
            comCodigo["confirmacao"] = resumo["confirmacao"]!.GetValue<string>();
            var concluido = await ChamarAsync(outro.ServiceProvider, "processar_revisao_fatura", comCodigo.ToJsonString());
            concluido["sucesso"]!.GetValue<bool>().Should().BeTrue(concluido.ToJsonString());
            var dados = concluido.ToJsonString();

            respostaApi.Total.Should().Be(2);
            respostaApi.Concluidos.Should().Be(2);
            respostaApi.RevisaoConcluida.Should().BeTrue();
            respostaApi.Sessao.LeituraParcialAceita.Should().BeTrue();
            dados.Should().Contain("\"concluidos\":2").And.Contain("\"revisaoConcluida\":true");
            (await StatusAsync(api)).Values.Should().Equal((await StatusAsync(mcp)).Values);
            (await StatusAsync(mcp)).Values.Should().OnlyContain(s => s == StatusItemConciliacao.Ignorado);
        }
    }

    [Fact]
    public async Task ProcessarRevisao_PrimeiraChamadaMcp_SimulaSemGravar()
    {
        var (scope, f) = await PrepararAsync();
        await using (scope)
        {
            var r = await SemearAsync(f, leituraParcial: false, 20m);
            var resumo = await ChamarAsync(scope.ServiceProvider, "processar_revisao_fatura",
                new { faturaId = r.FaturaId, conciliacaoId = r.SessaoId, itens = new[] { new { itemId = r.Itens[0], acao = "ignorar" } } });
            Status(resumo).Should().Be("aguardando_confirmacao", resumo.ToJsonString());
            (await StatusAsync(r)).Values.Should().OnlyContain(s => s == StatusItemConciliacao.Pendente);
        }
    }

    [Fact]
    public async Task PreviaReembolso_ApiEMcp_MesmasLinhas()
    {
        var (scope, f) = await PrepararAsync();
        await using (scope)
        {
            using var client = Factory.CreateClient();
            var r = await SemearAsync(f, leituraParcial: false, 100m);

            var http = await client.PostAsJsonAsync($"{Rota(r)}/itens/{r.Itens[0]}/previa-reembolso", new
            {
                contaPagarId = (Guid?)null, parcelarIgual = false, valorTotal = 100m,
                pagadoresIds = new[] { f.PagadorId, f.RecebedorId }, dataVencimento = "2026-09-20"
            });
            http.StatusCode.Should().Be(HttpStatusCode.OK, await http.Content.ReadAsStringAsync());
            var linhasApi = (await http.Content.ReadFromJsonAsync<PreviaReembolsoFaturaResponse[]>())!;

            var nomes = linhasApi.Select(l => l.PagadorNome).ToArray();
            var mcp = await ChamarAsync(scope.ServiceProvider, "previa_reembolso_item_fatura",
                new { faturaId = r.FaturaId, conciliacaoId = r.SessaoId, itemId = r.Itens[0], pagadoresNomes = nomes });
            var linhasMcp = mcp["linhas"]!.AsArray().Select(l => new
            {
                Pagador = l!["pagadorId"]!.GetValue<Guid>(),
                Valor = l["valor"]!.GetValue<decimal>(),
                Vencimento = l["vencimento"]!.GetValue<string>()
            });

            linhasMcp.Should().Equal(linhasApi.Select(l => new
            {
                Pagador = l.PagadorId,
                Valor = l.Valor,
                Vencimento = l.DataVencimento.ToString("dd/MM/yyyy")
            }), mcp.ToJsonString());
        }
    }
}
