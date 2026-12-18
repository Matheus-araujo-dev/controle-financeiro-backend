using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using ControleFinanceiro.Api.Tests.Financeiro;
using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.Financeiro.Common;
using ControleFinanceiro.Contracts.Financeiro.Common;
using ControleFinanceiro.Contracts.Financeiro.ContasPagar;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ControleFinanceiro.Api.Tests.FinanceAI.Agente;

/// <summary>
/// Paridade tela/API × MCP das validações de contas a pagar e a receber: a mesma entrada pela API
/// (que a tela usa) e pelo MCP produz o mesmo resultado — limites de texto e de parcelas,
/// componentes negativos, data de pagamento futura (só a liquidação; vencimento futuro é permitido),
/// aviso de duplicata com <c>criarMesmoAssim</c> e <c>forcarProximaFatura</c> na edição.
/// </summary>
public sealed class ValidacoesContasParidadeTests(CustomWebApplicationFactory factory) : AgenteTestBase(factory)
{
    private static DateOnly Hoje => DatasNegocio.Hoje;

    private static string Data(DateOnly data) => data.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    private static object CorpoApi(
        FinancialFixtureSeed.FixtureIds f, string descricao, decimal valor, DateOnly vencimento,
        string? observacao = null, string? numeroDocumento = null, int parcelas = 1, decimal desconto = 0m,
        DateOnly? dataLiquidacao = null, bool criarMesmoAssim = false) => new
        {
            dataEmissao = Data(Hoje),
            recebedorId = f.RecebedorId,
            dataVencimento = Data(vencimento),
            formaPagamentoId = f.FormaPagamentoManualId,
            contaBancariaId = dataLiquidacao is null ? (Guid?)null : f.ContaBancariaId,
            dataLiquidacao = dataLiquidacao is null ? null : Data(dataLiquidacao.Value),
            valorOriginal = valor,
            valorDesconto = desconto,
            quantidadeParcelas = parcelas,
            descricao,
            observacao,
            numeroDocumento,
            rateios = new[] { new { contaGerencialId = f.ContaGerencialDespesaId, valor = valor - desconto } },
            criarMesmoAssim
        };

    private static string ArgsMcp(
        string descricao, decimal valor, DateOnly vencimento, string? observacao = null, string? numeroDocumento = null,
        int? parcelas = null, decimal? desconto = null, DateOnly? dataPagamento = null, bool? criarMesmoAssim = null)
    {
        var args = new JsonObject
        {
            ["descricao"] = descricao,
            ["valor"] = valor,
            ["recebedor"] = "Fornecedor Fase 3",
            ["categoria"] = "Despesa Operacional",
            ["formaPagamento"] = "Pix manual",
            ["data"] = Data(Hoje),
            ["vencimento"] = Data(vencimento)
        };
        if (observacao is not null) args["observacao"] = observacao;
        if (numeroDocumento is not null) args["numeroDocumento"] = numeroDocumento;
        if (parcelas is not null) args["parcelas"] = parcelas;
        if (desconto is not null) args["desconto"] = desconto;
        if (dataPagamento is not null)
        {
            args["dataPagamento"] = Data(dataPagamento.Value);
            args["contaBancaria"] = "Conta operacional";
        }
        if (criarMesmoAssim is not null) args["criarMesmoAssim"] = criarMesmoAssim;
        return args.ToJsonString();
    }

    private static JsonObject Obj(string json) => JsonNode.Parse(json)!.AsObject();

    private static string MensagemPendente(JsonObject resposta, string campo) =>
        resposta["faltando"]!.AsArray().Single(p => p!["campo"]!.GetValue<string>() == campo)!["mensagem"]!.GetValue<string>();

    public static TheoryData<string, string> CasosInvalidos() => new()
    {
        { "descricao", RegrasLancamentoConta.MensagemDescricao },
        { "observacao", RegrasLancamentoConta.MensagemObservacao },
        { "numeroDocumento", RegrasLancamentoConta.MensagemNumeroDocumento },
        { "parcelas", RegrasLancamentoConta.MensagemParcelas },
        { "desconto", RegrasLancamentoConta.MensagemDesconto },
        { "dataPagamento", RegrasLancamentoConta.MensagemPagamentoFuturo }
    };

    [Theory]
    [MemberData(nameof(CasosInvalidos))]
    public async Task MesmaEntradaInvalida_ApiEMcp_RecusamComAMesmaMensagem(string caso, string mensagem)
    {
        var (scope, ids) = await PrepararAsync();
        await using (scope)
        {
            var f = ids;
            using var client = Factory.CreateClient();
            var venc = Hoje.AddDays(10);
            var amanha = Hoje.AddDays(1);
            var (api, mcp, campoMcp) = caso switch
            {
                "descricao" => (CorpoApi(f, new string('d', 201), 100m, venc), ArgsMcp(new string('d', 201), 100m, venc), "descricao"),
                "observacao" => (CorpoApi(f, "Obs longa", 100m, venc, observacao: new string('o', 1001)),
                    ArgsMcp("Obs longa", 100m, venc, observacao: new string('o', 1001)), "observacao"),
                "numeroDocumento" => (CorpoApi(f, "Doc longo", 100m, venc, numeroDocumento: new string('9', 81)),
                    ArgsMcp("Doc longo", 100m, venc, numeroDocumento: new string('9', 81)), "numeroDocumento"),
                "parcelas" => (CorpoApi(f, "Muitas parcelas", 1210m, venc, parcelas: 121),
                    ArgsMcp("Muitas parcelas", 1210m, venc, parcelas: 121), "parcelas"),
                "desconto" => (CorpoApi(f, "Desconto negativo", 100m, venc, desconto: -5m),
                    ArgsMcp("Desconto negativo", 100m, venc, desconto: -5m), "desconto"),
                _ => (CorpoApi(f, "Pago amanhã", 100m, amanha, dataLiquidacao: amanha),
                    ArgsMcp("Pago amanhã", 100m, amanha, dataPagamento: amanha), "dataPagamento")
            };

            var respostaApi = await client.PostAsJsonAsync("/api/v1/contas-pagar", api);
            var corpoApi = await respostaApi.Content.ReadAsStringAsync();
            respostaApi.StatusCode.Should().Be(HttpStatusCode.BadRequest, corpoApi);
            corpoApi.Should().Contain(mensagem);

            var respostaMcp = await ChamarAsync(scope.ServiceProvider, "criar_lancamento", mcp);
            Status(respostaMcp).Should().Be("incompleto", respostaMcp.ToJsonString());
            MensagemPendente(respostaMcp, campoMcp).Should().Be(mensagem);

            var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
            (await db.ContasPagar.AsNoTracking().CountAsync()).Should().Be(0);
        }
    }

    [Fact]
    public async Task NosLimites_ComVencimentoFuturo_ApiEMcpCriamIgual()
    {
        var (scope, ids) = await PrepararAsync();
        await using (scope)
        {
            var f = ids;
            using var client = Factory.CreateClient();
            var venc = Hoje.AddMonths(3);

            var api = await client.PostAsJsonAsync("/api/v1/contas-pagar",
                CorpoApi(f, new string('a', 200), 120m, venc, observacao: new string('o', 1000), numeroDocumento: new string('1', 80)));
            api.StatusCode.Should().Be(HttpStatusCode.Created, await api.Content.ReadAsStringAsync());

            var mcp = await ConfirmarAsync(scope.ServiceProvider, "criar_lancamento", Obj(
                ArgsMcp(new string('b', 200), 120m, venc, observacao: new string('o', 1000), numeroDocumento: new string('2', 80))));
            mcp["status"]!.GetValue<string>().Should().Be("concluido");

            // 120 parcelas é o máximo aceito nos dois canais.
            (await client.PostAsJsonAsync("/api/v1/contas-pagar", CorpoApi(f, "Parcelado API", 1200m, venc, parcelas: 120)))
                .StatusCode.Should().Be(HttpStatusCode.Created);
            var parcelado = await ConfirmarAsync(scope.ServiceProvider, "criar_lancamento", Obj(ArgsMcp("Parcelado MCP", 1200m, venc, parcelas: 120)));
            parcelado["resultado"]!["parcelas"]!.GetValue<int>().Should().Be(120);

            var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
            (await db.ContasPagar.AsNoTracking().CountAsync(c => c.Descricao.StartsWith("aaaa"))).Should().Be(1);
            (await db.ContasPagar.AsNoTracking().CountAsync(c => c.Descricao.StartsWith("bbbb"))).Should().Be(1);
            (await db.ContasPagar.AsNoTracking().CountAsync(c => c.Descricao.StartsWith("Parcelado API"))).Should().Be(120);
            (await db.ContasPagar.AsNoTracking().CountAsync(c => c.Descricao.StartsWith("Parcelado MCP"))).Should().Be(120);
        }
    }

    [Fact]
    public async Task Liquidar_ComDataFutura_ApiEMcpRecusamComAMesmaMensagem()
    {
        var (scope, ids) = await PrepararAsync();
        await using (scope)
        {
            var f = ids;
            using var client = Factory.CreateClient();
            var criada = await client.PostAsJsonAsync("/api/v1/contas-pagar", CorpoApi(f, "Luz", 90m, Hoje.AddDays(5)));
            var id = (await criada.Content.ReadFromJsonAsync<JsonObject>())!["id"]!.GetValue<Guid>();
            var amanha = Hoje.AddDays(1);

            var api = await client.PostAsJsonAsync($"/api/v1/contas-pagar/{id}/liquidar",
                new { dataLiquidacao = Data(amanha), contaBancariaId = ids.ContaBancariaId, valorLiquidacao = 90m });
            api.StatusCode.Should().Be(HttpStatusCode.BadRequest);
            (await api.Content.ReadAsStringAsync()).Should().Contain(RegrasLancamentoConta.MensagemPagamentoFuturo);

            var mcp = await ChamarAsync(scope.ServiceProvider, "liquidar_lancamento",
                new { lancamento = id.ToString(), tipo = "pagar", data = Data(amanha) });
            Status(mcp).Should().Be("incompleto", mcp.ToJsonString());
            MensagemPendente(mcp, "data").Should().Be(RegrasLancamentoConta.MensagemPagamentoFuturo);
        }
    }

    [Fact]
    public async Task ContaDuplicada_ApiEMcp_AvisamAsMesmasContas_ESoCriamComCriarMesmoAssim()
    {
        var (scope, ids) = await PrepararAsync();
        await using (scope)
        {
            var f = ids;
            using var client = Factory.CreateClient();
            var venc = Hoje.AddDays(7);
            var original = await client.PostAsJsonAsync("/api/v1/contas-pagar", CorpoApi(f, "Internet", 100m, venc));
            original.StatusCode.Should().Be(HttpStatusCode.Created);
            var originalId = (await original.Content.ReadFromJsonAsync<JsonObject>())!["id"]!.GetValue<Guid>();

            // API (tela): 409 com a lista de contas parecidas.
            var api = await client.PostAsJsonAsync("/api/v1/contas-pagar", CorpoApi(f, "Internet", 100m, venc));
            api.StatusCode.Should().Be(HttpStatusCode.Conflict);
            var aviso = (await api.Content.ReadFromJsonAsync<ContaDuplicadaErrorResponse>(ApiTestClient.Json))!;
            aviso.Code.Should().Be("CONTA_DUPLICADA");
            aviso.Duplicadas.Select(d => d.Id).Should().Equal(originalId);

            // MCP: a prévia mostra a mesma conta e pede criarMesmoAssim, sem gravar.
            var mcp = await ChamarAsync(scope.ServiceProvider, "criar_lancamento", ArgsMcp("Internet", 100m, venc));
            Status(mcp).Should().Be("incompleto", mcp.ToJsonString());
            MensagemPendente(mcp, "criarMesmoAssim").Should().Be(aviso.Message);
            mcp["avisos"]!.AsArray().Select(a => a!.GetValue<string>()).Should().Contain(a => a.Contains("Possível duplicata") && a.Contains("Internet"));

            var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
            (await db.ContasPagar.AsNoTracking().CountAsync()).Should().Be(1);

            // Confirmado nos dois canais: cada um cria a sua.
            (await client.PostAsJsonAsync("/api/v1/contas-pagar", CorpoApi(f, "Internet", 100m, venc, criarMesmoAssim: true)))
                .StatusCode.Should().Be(HttpStatusCode.Created);
            await ConfirmarAsync(scope.ServiceProvider, "criar_lancamento", Obj(ArgsMcp("Internet", 100m, venc, criarMesmoAssim: true)));
            (await db.ContasPagar.AsNoTracking().CountAsync()).Should().Be(3);
        }
    }

    [Fact]
    public async Task Parcelamento_NaoEhDuplicataDeSiMesmo_EValorDiferenteNaoAvisa()
    {
        var (scope, ids) = await PrepararAsync();
        await using (scope)
        {
            var f = ids;
            using var client = Factory.CreateClient();
            var venc = Hoje.AddDays(7);
            (await client.PostAsJsonAsync("/api/v1/contas-pagar", CorpoApi(f, "Curso", 300m, venc, parcelas: 3)))
                .StatusCode.Should().Be(HttpStatusCode.Created);
            (await client.PostAsJsonAsync("/api/v1/contas-pagar", CorpoApi(f, "Curso", 999m, venc)))
                .StatusCode.Should().Be(HttpStatusCode.Created);

            var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
            (await db.ContasPagar.AsNoTracking().CountAsync()).Should().Be(4);
        }
    }

    [Fact]
    public async Task ContaReceberDuplicada_ApiEMcp_MesmoAviso()
    {
        var (scope, ids) = await PrepararAsync();
        await using (scope)
        {
            using var client = Factory.CreateClient();
            var venc = Hoje.AddDays(7);
            object Corpo(bool confirmar) => new
            {
                dataEmissao = Data(Hoje),
                pagadorId = ids.PagadorId,
                dataVencimento = Data(venc),
                formaPagamentoId = ids.FormaPagamentoManualId,
                valorOriginal = 250m,
                quantidadeParcelas = 1,
                descricao = "Consultoria",
                rateios = new[] { new { contaGerencialId = ids.ContaGerencialReceitaId, valor = 250m } },
                criarMesmoAssim = confirmar
            };
            (await client.PostAsJsonAsync("/api/v1/contas-receber", Corpo(false))).StatusCode.Should().Be(HttpStatusCode.Created);

            var api = await client.PostAsJsonAsync("/api/v1/contas-receber", Corpo(false));
            api.StatusCode.Should().Be(HttpStatusCode.Conflict);
            var aviso = (await api.Content.ReadFromJsonAsync<ContaDuplicadaErrorResponse>(ApiTestClient.Json))!;

            var mcp = await ChamarAsync(scope.ServiceProvider, "criar_recebimento", new
            {
                descricao = "Consultoria",
                valor = 250m,
                pagador = "Cliente Fase 3",
                categoria = "Receita de Servicos",
                formaPagamento = "Pix manual",
                data = Data(Hoje),
                vencimento = Data(venc)
            });
            Status(mcp).Should().Be("incompleto", mcp.ToJsonString());
            MensagemPendente(mcp, "criarMesmoAssim").Should().Be(aviso.Message);
            aviso.Duplicadas.Should().ContainSingle();
        }
    }

    [Fact]
    public async Task AlterarParaFaturaFechada_ApiEMcp_PedemForcarProximaFatura_EVaoParaAMesmaFatura()
    {
        var (scope, ids) = await PrepararAsync();
        await using (scope)
        {
            using var client = Factory.CreateClient();
            var dataFechada = new DateOnly(2026, 4, 5);
            var outraData = new DateOnly(2026, 6, 5);
            var compraFechada = await client.CriarCompraCartaoAsync(ids, dataFechada, dataFechada.AddDays(30), 10m, "Na fatura fechada", ids.PagadorId);
            var viaApi = await client.CriarCompraCartaoAsync(ids, outraData, outraData.AddDays(30), 20m, "Edita pela API", ids.PagadorId);
            var viaMcp = await client.CriarCompraCartaoAsync(ids, outraData, outraData.AddDays(30), 30m, "Edita pelo MCP", ids.PagadorId);
            (await client.GetAsync("/api/v1/faturas?pageSize=50")).EnsureSuccessStatusCode();
            var fechada = await client.ObterAsync<ContaPagarDetalheResponse>($"/api/v1/contas-pagar/{compraFechada}");
            var faturas = await client.GetFromJsonAsync<JsonElement>("/api/v1/faturas?pageSize=50");
            var faturaId = faturas.GetProperty("items").EnumerateArray()
                .Single(x => x.GetProperty("competencia").GetString() == fechada.CompetenciaFaturaCartao).GetProperty("id").GetGuid();
            (await client.PostAsync($"/api/v1/faturas/{faturaId}/fechar", null)).EnsureSuccessStatusCode();

            // API (tela): 422 FATURA_INDISPONIVEL; com ForcarProximaFatura vai para a próxima fatura.
            var original = await client.ObterAsync<ContaPagarDetalheResponse>($"/api/v1/contas-pagar/{viaApi}");
            AtualizarContaPagarRequest Edicao(bool forcar) => new(
                original.Id, original.NumeroDocumento, original.DataEmissao, original.PagadorId, original.RecebedorId,
                original.DataVencimento, original.FormaPagamentoId, original.CartaoId, original.ContaBancariaId,
                DataLiquidacao: null, original.ValorOriginal, original.ValorDesconto, original.ValorJuros, original.ValorMulta,
                original.QuantidadeParcelas, original.Descricao, original.Observacao,
                [new RateioRequest(ids.ContaGerencialDespesaId, original.ValorLiquido)], Recorrencia: null,
                DataCompra: dataFechada, ForcarProximaFatura: forcar);
            var semForcar = await client.PutAsJsonAsync($"/api/v1/contas-pagar/{viaApi}", Edicao(false), ApiTestClient.Json);
            semForcar.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, await semForcar.Content.ReadAsStringAsync());
            var comForcar = await client.PutAsJsonAsync($"/api/v1/contas-pagar/{viaApi}", Edicao(true), ApiTestClient.Json);
            comForcar.StatusCode.Should().Be(HttpStatusCode.OK, await comForcar.Content.ReadAsStringAsync());
            var competenciaApi = (await client.ObterAsync<ContaPagarDetalheResponse>($"/api/v1/contas-pagar/{viaApi}")).CompetenciaFaturaCartao;
            competenciaApi.Should().NotBe(fechada.CompetenciaFaturaCartao);

            // MCP: mesma recusa e mesma fatura de destino com forcarProximaFatura.
            var args = new { id = viaMcp.ToString(), tipo = "pagar", dataCompra = Data(dataFechada) };
            var resumo = await ChamarAsync(scope.ServiceProvider, "alterar_lancamento", args);
            var comCodigo = JsonSerializer.SerializeToNode(args)!.AsObject();
            comCodigo["confirmacao"] = resumo["confirmacao"]!.GetValue<string>();
            var recusa = await ChamarAsync(scope.ServiceProvider, "alterar_lancamento", comCodigo.ToJsonString());
            recusa["codigo"]!.GetValue<string>().Should().Be("FATURA_INDISPONIVEL", recusa.ToJsonString());

            await ConfirmarAsync(scope.ServiceProvider, "alterar_lancamento",
                new { id = viaMcp.ToString(), tipo = "pagar", dataCompra = Data(dataFechada), forcarProximaFatura = true });
            (await client.ObterAsync<ContaPagarDetalheResponse>($"/api/v1/contas-pagar/{viaMcp}")).CompetenciaFaturaCartao
                .Should().Be(competenciaApi);
        }
    }
}
