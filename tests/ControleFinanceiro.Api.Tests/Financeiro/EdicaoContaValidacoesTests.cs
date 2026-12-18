using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using ControleFinanceiro.Api.Tests.FinanceAI.Agente;
using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.Financeiro.Common;
using ControleFinanceiro.Contracts.Financeiro.Common;
using ControleFinanceiro.Contracts.Financeiro.ContasPagar;
using ControleFinanceiro.Contracts.Financeiro.ContasReceber;
using ControleFinanceiro.Domain.Financeiro;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ControleFinanceiro.Api.Tests.Financeiro;

/// <summary>
/// Hotfix das validações de contas na edição (code review dos PRs #391/#630): a edição valida a data
/// de liquidação efetiva, aceita a quantidade de parcelas que a conta já tem (teto de 120 é só na
/// criação) e conta o marcador " n/N" uma vez só, sem recusar descrição que não mudou.
/// </summary>
public sealed class EdicaoContaValidacoesTests(CustomWebApplicationFactory factory) : AgenteTestBase(factory)
{
    private static DateOnly Hoje => DatasNegocio.Hoje;

    private static string Data(DateOnly data) => data.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    private static object CorpoPagar(FinancialFixtureSeed.FixtureIds f, string descricao, decimal valor, int parcelas = 1) => new
    {
        dataEmissao = Data(Hoje),
        recebedorId = f.RecebedorId,
        dataVencimento = Data(Hoje.AddDays(10)),
        formaPagamentoId = f.FormaPagamentoManualId,
        valorOriginal = valor,
        quantidadeParcelas = parcelas,
        descricao,
        rateios = new[] { new { contaGerencialId = f.ContaGerencialDespesaId, valor } }
    };

    private static async Task<Guid> CriarPagarAsync(HttpClient client, object corpo)
    {
        var resposta = await client.PostAsJsonAsync("/api/v1/contas-pagar", corpo);
        resposta.StatusCode.Should().Be(HttpStatusCode.Created, await resposta.Content.ReadAsStringAsync());
        return (await resposta.Content.ReadFromJsonAsync<JsonObject>())!["id"]!.GetValue<Guid>();
    }

    private static AtualizarContaPagarRequest EdicaoPagar(
        ContaPagarDetalheResponse c, FinancialFixtureSeed.FixtureIds f,
        string? descricao = null, string? observacao = null, DateOnly? dataLiquidacao = null) => new(
        c.Id, c.NumeroDocumento, c.DataEmissao, c.PagadorId, c.RecebedorId, c.DataVencimento, c.FormaPagamentoId,
        c.CartaoId, dataLiquidacao is null ? c.ContaBancariaId : f.ContaBancariaId, dataLiquidacao,
        c.ValorOriginal, c.ValorDesconto, c.ValorJuros, c.ValorMulta, c.QuantidadeParcelas,
        descricao ?? c.Descricao, observacao ?? c.Observacao,
        [new RateioRequest(f.ContaGerencialDespesaId, c.ValorLiquido)], Recorrencia: null);

    // ---- Item 1: data de liquidação futura na edição ----

    [Fact]
    public async Task Editar_ComDataDeLiquidacaoFutura_Recusa400_ENaoLiquida()
    {
        var (scope, f) = await PrepararAsync();
        await using (scope)
        {
            using var client = Factory.CreateClient();
            var id = await CriarPagarAsync(client, CorpoPagar(f, "Aluguel", 900m));
            var conta = await client.ObterAsync<ContaPagarDetalheResponse>($"/api/v1/contas-pagar/{id}");

            var resposta = await client.PutAsJsonAsync($"/api/v1/contas-pagar/{id}",
                EdicaoPagar(conta, f, dataLiquidacao: Hoje.AddDays(1)), ApiTestClient.Json);

            resposta.StatusCode.Should().Be(HttpStatusCode.BadRequest, await resposta.Content.ReadAsStringAsync());
            (await resposta.Content.ReadAsStringAsync()).Should().Contain(RegrasLancamentoConta.MensagemPagamentoFuturo);
            var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
            (await db.ContasPagar.AsNoTracking().SingleAsync(c => c.Id == id)).StatusContaId.Should().NotBe(StatusConta.LiquidadaId);
        }
    }

    [Fact]
    public async Task Editar_ComDataDeLiquidacaoHoje_Liquida()
    {
        var (scope, f) = await PrepararAsync();
        await using (scope)
        {
            using var client = Factory.CreateClient();
            var id = await CriarPagarAsync(client, CorpoPagar(f, "Condominio", 500m));
            var conta = await client.ObterAsync<ContaPagarDetalheResponse>($"/api/v1/contas-pagar/{id}");

            var resposta = await client.PutAsJsonAsync($"/api/v1/contas-pagar/{id}",
                EdicaoPagar(conta, f, dataLiquidacao: Hoje), ApiTestClient.Json);

            resposta.StatusCode.Should().Be(HttpStatusCode.OK, await resposta.Content.ReadAsStringAsync());
        }
    }

    [Fact]
    public async Task EditarContaReceber_ComDataDeRecebimentoFutura_Recusa400()
    {
        var (scope, f) = await PrepararAsync();
        await using (scope)
        {
            using var client = Factory.CreateClient();
            var criada = await client.PostAsJsonAsync("/api/v1/contas-receber", new
            {
                dataEmissao = Data(Hoje),
                pagadorId = f.PagadorId,
                dataVencimento = Data(Hoje.AddDays(10)),
                formaPagamentoId = f.FormaPagamentoManualId,
                valorOriginal = 300m,
                quantidadeParcelas = 1,
                descricao = "Consultoria edicao",
                rateios = new[] { new { contaGerencialId = f.ContaGerencialReceitaId, valor = 300m } }
            });
            criada.StatusCode.Should().Be(HttpStatusCode.Created, await criada.Content.ReadAsStringAsync());
            var id = (await criada.Content.ReadFromJsonAsync<JsonObject>())!["id"]!.GetValue<Guid>();
            var c = await client.ObterAsync<ContaReceberDetalheResponse>($"/api/v1/contas-receber/{id}");

            var edicao = new AtualizarContaReceberRequest(
                c.Id, c.NumeroDocumento, c.DataEmissao, c.RecebedorId, c.PagadorId, c.DataVencimento, c.FormaPagamentoId,
                c.CartaoId, f.ContaBancariaId, Hoje.AddDays(1), c.ValorOriginal, c.ValorDesconto, c.ValorJuros, c.ValorMulta,
                c.QuantidadeParcelas, c.Descricao, c.Observacao,
                [new RateioRequest(f.ContaGerencialReceitaId, c.ValorLiquido)], Recorrencia: null);
            var resposta = await client.PutAsJsonAsync($"/api/v1/contas-receber/{id}", edicao, ApiTestClient.Json);

            resposta.StatusCode.Should().Be(HttpStatusCode.BadRequest, await resposta.Content.ReadAsStringAsync());
            (await resposta.Content.ReadAsStringAsync()).Should().Contain(RegrasLancamentoConta.MensagemRecebimentoFuturo);
        }
    }

    // ---- Item 2: contas antigas com 121–360 parcelas ----

    [Fact]
    public async Task ContaAntigaCom150Parcelas_ContinuaEditavel_MasNovaCom121EhRecusada()
    {
        var (scope, f) = await PrepararAsync();
        await using (scope)
        {
            using var client = Factory.CreateClient();
            var id = await CriarPagarAsync(client, CorpoPagar(f, "Financiamento", 200m, parcelas: 2));
            var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
            // Simula a conta antiga (antes do teto de 120): 150 parcelas.
            await db.ContasPagar.Where(c => c.Descricao.StartsWith("Financiamento"))
                .ExecuteUpdateAsync(s => s.SetProperty(c => c.QuantidadeParcelas, 150)
                    .SetProperty(c => c.Descricao, c => c.NumeroParcela == 1 ? "Financiamento 1/150" : "Financiamento 2/150"));
            var conta = await client.ObterAsync<ContaPagarDetalheResponse>($"/api/v1/contas-pagar/{id}");
            conta.QuantidadeParcelas.Should().Be(150);

            var edicao = await client.PutAsJsonAsync($"/api/v1/contas-pagar/{id}",
                EdicaoPagar(conta, f, observacao: "renegociado"), ApiTestClient.Json);
            edicao.StatusCode.Should().Be(HttpStatusCode.OK, await edicao.Content.ReadAsStringAsync());

            var nova = await client.PostAsJsonAsync("/api/v1/contas-pagar", CorpoPagar(f, "Nova longa", 1210m, parcelas: 121));
            nova.StatusCode.Should().Be(HttpStatusCode.BadRequest);
            (await nova.Content.ReadAsStringAsync()).Should().Contain(RegrasLancamentoConta.MensagemParcelas);
        }
    }

    // ---- Item 3: marcador " n/N" contado uma vez e descrição sem mudança aceita ----

    [Fact]
    public async Task ParcelaComDescricaoLonga_EdicaoSemMudarDescricao_ApiEMcpAceitam()
    {
        var (scope, f) = await PrepararAsync();
        await using (scope)
        {
            using var client = Factory.CreateClient();
            var baseDescricao = new string('p', 194); // 194 + " 12/12" = 200: o máximo com 12 parcelas
            var id = await CriarPagarAsync(client, CorpoPagar(f, baseDescricao, 1200m, parcelas: 12));
            var conta = await client.ObterAsync<ContaPagarDetalheResponse>($"/api/v1/contas-pagar/{id}");
            conta.Descricao.Should().Be(baseDescricao + " 1/12");

            var api = await client.PutAsJsonAsync($"/api/v1/contas-pagar/{id}",
                EdicaoPagar(conta, f, observacao: "sem mudar a descrição"), ApiTestClient.Json);
            api.StatusCode.Should().Be(HttpStatusCode.OK, await api.Content.ReadAsStringAsync());

            var mcp = await ConfirmarAsync(scope.ServiceProvider, "alterar_lancamento",
                new { id = id.ToString(), tipo = "pagar", observacao = "pelo MCP" });
            mcp["status"]!.GetValue<string>().Should().Be("concluido");
        }
    }

    [Fact]
    public async Task ParcelaComDescricaoLonga_NovaDescricao_ContaOMarcadorUmaVez()
    {
        var (scope, f) = await PrepararAsync();
        await using (scope)
        {
            using var client = Factory.CreateClient();
            var id = await CriarPagarAsync(client, CorpoPagar(f, "Curso longo", 1200m, parcelas: 12));
            var conta = await client.ObterAsync<ContaPagarDetalheResponse>($"/api/v1/contas-pagar/{id}");

            // Nova descrição com o marcador já presente: 194 + " 1/12" cabe (o marcador conta uma vez).
            var cabe = await client.PutAsJsonAsync($"/api/v1/contas-pagar/{id}",
                EdicaoPagar(conta, f, descricao: new string('q', 194) + " 1/12"), ApiTestClient.Json);
            cabe.StatusCode.Should().Be(HttpStatusCode.OK, await cabe.Content.ReadAsStringAsync());

            conta = await client.ObterAsync<ContaPagarDetalheResponse>($"/api/v1/contas-pagar/{id}");
            var naoCabe = await client.PutAsJsonAsync($"/api/v1/contas-pagar/{id}",
                EdicaoPagar(conta, f, descricao: new string('r', 195) + " 1/12"), ApiTestClient.Json);
            naoCabe.StatusCode.Should().Be(HttpStatusCode.BadRequest, await naoCabe.Content.ReadAsStringAsync());
            (await naoCabe.Content.ReadAsStringAsync()).Should().Contain("no máximo 194 caracteres");
        }
    }
}
