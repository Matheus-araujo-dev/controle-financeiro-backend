using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using ControleFinanceiro.Api.Tests.Financeiro;
using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.Financeiro.Common;
using ControleFinanceiro.Contracts.Financeiro.Common;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ControleFinanceiro.Api.Tests.FinanceAI.Agente;

/// <summary>
/// Aviso de duplicata (hotfix do review #391): compara o valor que fica gravado (1ª parcela, parte de
/// cada pessoa), não confunde parcela/mês de recorrência com lançamento avulso, deixa a compra no
/// cartão fora (como a tela), vale igual no lote da API, e a prévia do MCP usa a mesma regra de
/// descrição parcelada da execução.
/// </summary>
public sealed class DuplicidadeContaParidadeTests(CustomWebApplicationFactory factory) : AgenteTestBase(factory)
{
    private static DateOnly Hoje => DatasNegocio.Hoje;
    private static string Data(DateOnly data) => data.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    private static JsonObject Corpo(
        FinancialFixtureSeed.FixtureIds f, string descricao, decimal valor, DateOnly vencimento, int parcelas = 1,
        Guid[]? pagadores = null, bool criarMesmoAssim = false, object? recorrencia = null)
    {
        var corpo = JsonNode.Parse(System.Text.Json.JsonSerializer.Serialize(new
        {
            dataEmissao = Data(Hoje),
            recebedorId = f.RecebedorId,
            pagadorId = pagadores?[0] ?? f.PagadorId,
            dataVencimento = Data(vencimento),
            formaPagamentoId = f.FormaPagamentoManualId,
            valorOriginal = valor,
            quantidadeParcelas = parcelas,
            descricao,
            rateios = new[] { new { contaGerencialId = f.ContaGerencialDespesaId, valor } },
            criarMesmoAssim
        }))!.AsObject();
        if (pagadores is not null)
        {
            corpo["pagadoresAdicionaisIds"] = new JsonArray(pagadores.Select(p => (JsonNode)p.ToString()).ToArray());
            corpo["modoDivisao"] = "ContaPorPessoa";
        }
        if (recorrencia is not null)
            corpo["recorrencia"] = JsonNode.Parse(System.Text.Json.JsonSerializer.Serialize(recorrencia));
        return corpo;
    }

    private static async Task<HttpResponseMessage> PostAsync(HttpClient client, JsonObject corpo) =>
        await client.PostAsync("/api/v1/contas-pagar",
            new StringContent(corpo.ToJsonString(), System.Text.Encoding.UTF8, "application/json"));

    private static async Task CriadaAsync(HttpClient client, JsonObject corpo)
    {
        var r = await PostAsync(client, corpo);
        r.StatusCode.Should().Be(HttpStatusCode.Created, await r.Content.ReadAsStringAsync());
    }

    // ---- Item 5 ----

    [Fact]
    public async Task RecriacaoParcelada_EhAvisada_NaApiENoMcp()
    {
        var (scope, f) = await PrepararAsync();
        await using (scope)
        {
            using var client = Factory.CreateClient();
            var venc = Hoje.AddDays(7);
            await CriadaAsync(client, Corpo(f, "Curso de ingles", 300m, venc, parcelas: 3));

            var api = await PostAsync(client, Corpo(f, "Curso de ingles", 300m, venc, parcelas: 3));
            api.StatusCode.Should().Be(HttpStatusCode.Conflict, await api.Content.ReadAsStringAsync());

            var mcp = await ChamarAsync(scope.ServiceProvider, "criar_lancamento", new
            {
                descricao = "Curso de ingles", valor = 300m, parcelas = 3, recebedor = "Fornecedor Fase 3",
                categoria = "Despesa Operacional", formaPagamento = "Pix manual", data = Data(Hoje), vencimento = Data(venc)
            });
            Status(mcp).Should().Be("incompleto", mcp.ToJsonString());
            Campos(mcp).Should().Contain("criarMesmoAssim");
        }
    }

    [Fact]
    public async Task RecriacaoDivididaUmaContaPorPessoa_EhAvisada()
    {
        var (scope, f) = await PrepararAsync();
        await using (scope)
        {
            using var client = Factory.CreateClient();
            var venc = Hoje.AddDays(7);
            Guid[] pessoas = [f.PagadorId, f.MembroId];
            await CriadaAsync(client, Corpo(f, "Internet dividida", 200m, venc, pagadores: pessoas));

            var api = await PostAsync(client, Corpo(f, "Internet dividida", 200m, venc, pagadores: pessoas));
            api.StatusCode.Should().Be(HttpStatusCode.Conflict, await api.Content.ReadAsStringAsync());
            var aviso = (await api.Content.ReadFromJsonAsync<ContaDuplicadaErrorResponse>(ApiTestClient.Json))!;
            aviso.Duplicadas.Should().HaveCount(2).And.OnlyContain(d => d.ValorLiquido == 100m);
        }
    }

    // ---- Item 6 ----

    [Fact]
    public async Task ParcelaOuMesDeRecorrenciaExistente_NaoEhDuplicataDeLancamentoAvulso()
    {
        var (scope, f) = await PrepararAsync();
        await using (scope)
        {
            using var client = Factory.CreateClient();
            var venc = Hoje.AddDays(7);
            await CriadaAsync(client, Corpo(f, "Academia", 300m, venc, parcelas: 3));
            await CriadaAsync(client, Corpo(f, "Academia", 100m, venc));

            await CriadaAsync(client, Corpo(f, "Streaming", 50m, venc, recorrencia: new
            {
                tipoPeriodicidade = "Mensal", tipoDia = "DiaFixo", diaOrdemMensal = venc.Day, dataInicio = Data(venc)
            }));
            await CriadaAsync(client, Corpo(f, "Streaming", 50m, venc));

            var mcp = await ChamarAsync(scope.ServiceProvider, "criar_lancamento", new
            {
                descricao = "Academia", valor = 100m, recebedor = "Fornecedor Fase 3",
                categoria = "Despesa Operacional", formaPagamento = "Pix manual", data = Data(Hoje), vencimento = Data(venc)
            });
            // A avulsa criada acima é a única duplicata possível; a parcela 1/3 não entra.
            mcp["avisos"]!.AsArray().Select(a => a!.GetValue<string>()).Should().ContainSingle(a => a.Contains("Possível duplicata"))
                .Which.Should().NotContain("1/3");
        }
    }

    // ---- Item 7 ----

    [Fact]
    public async Task CompraNoCartao_FicaForaDoAviso_ComoNaTela()
    {
        var (scope, f) = await PrepararAsync();
        await using (scope)
        {
            using var client = Factory.CreateClient();
            var data = Hoje.AddDays(-2);
            await client.CriarCompraCartaoAsync(f, data, data.AddDays(30), 45m, "Mercado cartao", f.PagadorId);
            await client.CriarCompraCartaoAsync(f, data, data.AddDays(30), 45m, "Mercado cartao", f.PagadorId);

            var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
            (await db.ContasPagar.AsNoTracking().CountAsync(c => c.Descricao == "Mercado cartao")).Should().Be(2);
        }
    }

    // ---- Item 8 ----

    [Fact]
    public async Task LoteDaApi_PassaPeloAviso_ComoAApiEOMcp()
    {
        var (scope, f) = await PrepararAsync();
        await using (scope)
        {
            using var client = Factory.CreateClient();
            var venc = Hoje.AddDays(7);
            await CriadaAsync(client, Corpo(f, "Agua", 80m, venc));

            var lote = new JsonObject
            {
                ["itens"] = new JsonArray(
                    new JsonObject { ["acao"] = "criar", ["dados"] = Corpo(f, "Agua", 80m, venc) },
                    new JsonObject { ["acao"] = "criar", ["dados"] = Corpo(f, "Agua", 80m, venc, criarMesmoAssim: true) })
            };
            var resposta = await client.PostAsync("/api/v1/contas-pagar/lote",
                new StringContent(lote.ToJsonString(), System.Text.Encoding.UTF8, "application/json"));
            var corpo = await resposta.Content.ReadAsStringAsync();
            resposta.StatusCode.Should().Be(HttpStatusCode.OK, corpo);
            var itens = JsonNode.Parse(corpo)!["itens"]!.AsArray();
            itens[0]!["status"]!.GetValue<string>().Should().Be("recusado", corpo);
            itens[0]!["motivo"]!.GetValue<string>().Should().Contain("Já existe um lançamento em aberto");
            itens[1]!["status"]!.GetValue<string>().Should().Be("ok", corpo);
        }
    }

    // ---- Review #397 (1): lote ----

    private static async Task<JsonArray> LoteAsync(HttpClient client, string recurso, bool atomico, params JsonObject[] dados)
    {
        var lote = new JsonObject
        {
            ["atomico"] = atomico,
            ["itens"] = new JsonArray(dados.Select(d => (JsonNode)new JsonObject { ["acao"] = "criar", ["dados"] = d }).ToArray())
        };
        var resposta = await client.PostAsync($"/api/v1/{recurso}/lote",
            new StringContent(lote.ToJsonString(), System.Text.Encoding.UTF8, "application/json"));
        var corpo = await resposta.Content.ReadAsStringAsync();
        resposta.StatusCode.Should().Be(HttpStatusCode.OK, corpo);
        return JsonNode.Parse(corpo)!["itens"]!.AsArray();
    }

    private static JsonObject CorpoReceber(FinancialFixtureSeed.FixtureIds f, string descricao, decimal valor, DateOnly venc,
        Guid[]? pagadores = null, decimal[]? valores = null) => JsonNode.Parse(System.Text.Json.JsonSerializer.Serialize(new
        {
            dataEmissao = Data(Hoje),
            pagadorId = pagadores?[0] ?? f.PagadorId,
            dataVencimento = Data(venc),
            formaPagamentoId = f.FormaPagamentoManualId,
            valorOriginal = valor,
            quantidadeParcelas = 1,
            descricao,
            rateios = new[] { new { contaGerencialId = f.ContaGerencialReceitaId, valor } },
            pagadoresAdicionaisIds = pagadores,
            valoresPorPagador = valores,
            modoDivisao = pagadores is null ? null : "ContaPorPessoa"
        }))!.AsObject();

    [Fact]
    public async Task LoteAtomico_ComUmItemDuplicado_NaoGravaNada()
    {
        var (scope, f) = await PrepararAsync();
        await using (scope)
        {
            using var client = Factory.CreateClient();
            var venc = Hoje.AddDays(7);
            await CriadaAsync(client, Corpo(f, "Agua atomico", 80m, venc));

            var itens = await LoteAsync(client, "contas-pagar", atomico: true,
                Corpo(f, "Luz atomico", 50m, venc), Corpo(f, "Agua atomico", 80m, venc));

            itens.Select(i => i!["status"]!.GetValue<string>()).Should().NotContain("ok");
            var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
            (await db.ContasPagar.AsNoTracking().CountAsync(c => c.Descricao == "Luz atomico")).Should().Be(0);
            (await db.ContasPagar.AsNoTracking().CountAsync(c => c.Descricao == "Agua atomico")).Should().Be(1);
        }
    }

    [Fact]
    public async Task DoisItensIguaisNoMesmoLote_OSegundoEhDuplicataDoPrimeiro()
    {
        var (scope, f) = await PrepararAsync();
        await using (scope)
        {
            using var client = Factory.CreateClient();
            var venc = Hoje.AddDays(7);
            var itens = await LoteAsync(client, "contas-pagar", atomico: false,
                Corpo(f, "Gas repetido", 60m, venc), Corpo(f, "Gas repetido", 60m, venc));

            itens[0]!["status"]!.GetValue<string>().Should().Be("ok");
            itens[1]!["status"]!.GetValue<string>().Should().Be("recusado");
            var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
            (await db.ContasPagar.AsNoTracking().CountAsync(c => c.Descricao == "Gas repetido")).Should().Be(1);
        }
    }

    [Fact]
    public async Task LoteDeContasAReceber_PassaPeloAviso()
    {
        var (scope, f) = await PrepararAsync();
        await using (scope)
        {
            using var client = Factory.CreateClient();
            var venc = Hoje.AddDays(7);
            var itens = await LoteAsync(client, "contas-receber", atomico: false,
                CorpoReceber(f, "Aluguel recebido", 500m, venc), CorpoReceber(f, "Aluguel recebido", 500m, venc));

            itens[0]!["status"]!.GetValue<string>().Should().Be("ok");
            itens[1]!["status"]!.GetValue<string>().Should().Be("recusado");
            itens[1]!["motivo"]!.GetValue<string>().Should().Contain("Já existe um lançamento em aberto");
        }
    }

    [Fact]
    public async Task LoteDoMcp_DoisItensIguais_OSegundoEhRecusadoComoNaApi()
    {
        var (scope, f) = await PrepararAsync();
        await using (scope)
        {
            var venc = Data(Hoje.AddDays(7));
            object Item() => new
            {
                descricao = "Pao repetido", valor = 12m, recebedor = "Fornecedor Fase 3",
                categoria = "Despesa Operacional", formaPagamento = "Pix manual", data = Data(Hoje), vencimento = venc
            };
            var args = new { itens = new[] { Item(), Item() }, atomico = false };
            var resumo = await ChamarAsync(scope.ServiceProvider, "criar_lancamento", args);
            var comCodigo = JsonNode.Parse(System.Text.Json.JsonSerializer.Serialize(args))!.AsObject();
            comCodigo["confirmacao"] = resumo["confirmacao"]?.GetValue<string>();
            var resultado = await ChamarAsync(scope.ServiceProvider, "criar_lancamento", comCodigo.ToJsonString());

            var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
            (await db.ContasPagar.AsNoTracking().CountAsync(c => c.Descricao == "Pao repetido")).Should().Be(1, resultado.ToJsonString());
            resultado.ToJsonString().Should().Contain("recusado");
        }
    }

    // ---- Review #397 (2): valor amarrado à pessoa ----

    [Fact]
    public async Task ReceberDividido_ValorAmarradoAPessoa_NaoCruzaPessoas()
    {
        var (scope, f) = await PrepararAsync();
        await using (scope)
        {
            using var client = Factory.CreateClient();
            var venc = Hoje.AddDays(7);
            Guid a = f.PagadorId, b = f.MembroId;
            // Existente: só A, R$ 70.
            (await client.PostAsJsonAsync("/api/v1/contas-receber", CorpoReceber(f, "Mensalidade div", 70m, venc, pagadores: [a])))
                .StatusCode.Should().Be(HttpStatusCode.Created);

            // Nova: A=30, B=70 — a conta de 70 seria de B, não de A: não é duplicata.
            var nova = await client.PostAsJsonAsync("/api/v1/contas-receber",
                CorpoReceber(f, "Mensalidade div", 100m, venc, pagadores: [a, b], valores: [30m, 70m]));
            nova.StatusCode.Should().Be(HttpStatusCode.Created, await nova.Content.ReadAsStringAsync());

            // Nova: A=70, B=30 — A já tem 70: é duplicata.
            var dup = await client.PostAsJsonAsync("/api/v1/contas-receber",
                CorpoReceber(f, "Mensalidade div", 100m, venc, pagadores: [a, b], valores: [70m, 30m]));
            dup.StatusCode.Should().Be(HttpStatusCode.Conflict, await dup.Content.ReadAsStringAsync());
        }
    }

    // ---- Review #397 (3): valor filtrado no banco ----

    [Fact]
    public async Task MuitasCandidatasParecidas_ADuplicataRealNaoSomeAtrasDaJanela()
    {
        var (scope, f) = await PrepararAsync();
        await using (scope)
        {
            using var client = Factory.CreateClient();
            var venc = Hoje.AddDays(7);
            Guid a = f.PagadorId, b = f.MembroId;
            // 25 contas "Rateio X" de A entre 30 e 70 (a faixa min–max da divisão), nenhuma igual.
            for (var i = 0; i < 25; i++)
                await CriadaAsync(client, Corpo(f, $"Rateio X {i:00}", 31m + i, venc, pagadores: [a]));
            // A duplicata real: B com 70, descrição que ordena por último.
            await CriadaAsync(client, Corpo(f, "Rateio X zz", 70m, venc, pagadores: [b]));

            var nova = await PostAsync(client, CorpoComValores(Corpo(f, "Rateio X", 100m, venc, pagadores: [a, b]), [30m, 70m]));
            nova.StatusCode.Should().Be(HttpStatusCode.Conflict, await nova.Content.ReadAsStringAsync());
        }
    }

    private static JsonObject CorpoComValores(JsonObject corpo, decimal[] valores)
    {
        corpo["valoresPorPagador"] = new JsonArray(valores.Select(v => (JsonNode)v).ToArray());
        return corpo;
    }

    // ---- Item 9 ----

    [Fact]
    public async Task PreviaDoMcp_UsaAMesmaRegraDeDescricaoParceladaDaExecucao()
    {
        var (scope, f) = await PrepararAsync();
        await using (scope)
        {
            using var client = Factory.CreateClient();
            var descricao = new string('x', 196);
            var api = await PostAsync(client, Corpo(f, descricao, 1200m, Hoje.AddDays(7), parcelas: 12));
            api.StatusCode.Should().Be(HttpStatusCode.BadRequest);
            var mensagemApi = JsonNode.Parse(await api.Content.ReadAsStringAsync())!["errors"]!["Descricao"]![0]!.GetValue<string>();

            var mcp = await ChamarAsync(scope.ServiceProvider, "criar_lancamento", new
            {
                descricao, valor = 1200m, parcelas = 12, recebedor = "Fornecedor Fase 3",
                categoria = "Despesa Operacional", formaPagamento = "Pix manual", data = Data(Hoje)
            });
            Status(mcp).Should().Be("incompleto", mcp.ToJsonString());
            mcp["faltando"]!.AsArray().Single(p => p!["campo"]!.GetValue<string>() == "descricao")!["mensagem"]!
                .GetValue<string>().Should().Be(mensagemApi);
            RegrasLancamentoConta.ErroDescricao(descricao, 12).Should().Be(mensagemApi);
        }
    }
}
