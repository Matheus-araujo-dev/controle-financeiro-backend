using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using ControleFinanceiro.Api.Tests.FinanceAI.Agente;
using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.Financeiro.ContasPagar;
using ControleFinanceiro.Application.Financeiro.Recorrencias;
using ControleFinanceiro.Contracts.Financeiro.Reembolsos;
using ControleFinanceiro.Domain.Financeiro;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ControleFinanceiro.Api.Tests.Financeiro;

/// <summary>
/// Reembolso de despesa recorrente acompanha a recorrência: cada ocorrência (já gerada ou gerada depois
/// pelo horizonte) ganha o seu, sem duplicar; edição com propagação; cancelamento mantém liquidados;
/// backfill de reembolso avulso; MCP com o mesmo resumo da tela.
/// </summary>
public sealed class ReembolsoRecorrenteTests(CustomWebApplicationFactory factory) : AgenteTestBase(factory)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
    };

    private sealed record IdPayload(Guid Id);

    private static DateOnly MesAtualDia(int dia) => new(DatasNegocio.Hoje.Year, DatasNegocio.Hoje.Month, dia);

    private static async Task<Guid> CriarDespesaRecorrenteAsync(HttpClient client, FinancialFixtureSeed.FixtureIds f)
    {
        var resp = await client.PostAsJsonAsync("/api/v1/contas-pagar", new
        {
            dataEmissao = MesAtualDia(1).ToString("yyyy-MM-dd"),
            pagadorId = f.MembroId,
            recebedorId = f.RecebedorId,
            dataVencimento = MesAtualDia(20).ToString("yyyy-MM-dd"),
            formaPagamentoId = f.FormaPagamentoManualId,
            valorOriginal = 271.90m,
            quantidadeParcelas = 1,
            descricao = "Nextfit",
            rateios = new[] { new { contaGerencialId = f.ContaGerencialDespesaId, valor = 271.90m } },
            recorrencia = new
            {
                tipoPeriodicidade = "Mensal", tipoDia = "DiaFixo", diaOrdemMensal = 20,
                dataInicio = MesAtualDia(1).ToString("yyyy-MM-dd"), permiteEdicaoOcorrenciaIndividual = true
            }
        });
        resp.StatusCode.Should().Be(HttpStatusCode.Created, await resp.Content.ReadAsStringAsync());
        return (await resp.Content.ReadFromJsonAsync<IdPayload>())!.Id;
    }

    private static object ReembolsoPayload(FinancialFixtureSeed.FixtureIds f, Guid origem, bool? aplicar = null) => new
    {
        contaOrigemId = origem, parcelarIgual = false, valorTotal = 272.00m,
        pagadoresIds = new[] { f.PagadorId }, formaPagamentoId = f.FormaPagamentoManualId,
        dataVencimento = MesAtualDia(15).ToString("yyyy-MM-dd"),
        descricao = "Reembolso Nextfit", recebedorId = f.RecebedorId,
        aplicarNaRecorrencia = aplicar,
        rateios = new[] { new { contaGerencialId = f.ContaGerencialReceitaId, valor = 272.00m } }
    };

    private async Task<(List<ContaPagar> Ocorrencias, List<ContaReceber> Reembolsos)> LerAsync()
    {
        await using var scope = NovoEscopo();
        var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
        var ocorrencias = await db.ContasPagar.AsNoTracking()
            .Where(x => x.RegraRecorrenciaId != null && x.StatusContaId != StatusConta.CanceladaId)
            .OrderBy(x => x.DataVencimento).ToListAsync();
        var reembolsos = await db.ContasReceber.AsNoTracking().Where(x => x.ContaVinculadaId != null)
            .OrderBy(x => x.DataVencimento).ToListAsync();
        return (ocorrencias, reembolsos);
    }

    private async Task<int> GerarAteAsync(DateOnly ateData)
    {
        await using var scope = NovoEscopo();
        var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
        var regra = await db.RegrasRecorrencia.SingleAsync();
        return await scope.ServiceProvider.GetRequiredService<IContaPagarRecorrenciaService>()
            .GerarPorRegraAsync(regra, ateData, default);
    }

    private async Task LiquidarAsync(Guid contaReceberId, Guid contaBancariaId)
    {
        await using var scope = NovoEscopo();
        var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
        var conta = await db.ContasReceber.SingleAsync(x => x.Id == contaReceberId);
        conta.Liquidar(DatasNegocio.Hoje, contaBancariaId);
        await db.SaveChangesAsync();
    }

    private static async Task<CriarReembolsoContaPagarResponse> CriarReembolsoAsync(HttpClient client, object payload)
    {
        var resp = await client.PostAsJsonAsync("/api/v1/reembolsos/contas-pagar", payload);
        resp.StatusCode.Should().Be(HttpStatusCode.Created, await resp.Content.ReadAsStringAsync());
        return (await resp.Content.ReadFromJsonAsync<CriarReembolsoContaPagarResponse>(Json))!;
    }

    private async Task<System.Text.Json.Nodes.JsonObject> ConfirmarFerramentaAsync(IServiceProvider services, string ferramenta, object argumentos)
    {
        var resumo = await ChamarAsync(services, ferramenta, argumentos);
        Status(resumo).Should().Be("aguardando_confirmacao", resumo.ToJsonString());
        var comCodigo = JsonSerializer.SerializeToNode(argumentos)!.AsObject();
        comCodigo["confirmacao"] = resumo["confirmacao"]!.GetValue<string>();
        await using var novo = NovoEscopo();
        var concluido = await ChamarAsync(novo.ServiceProvider, ferramenta, comCodigo.ToJsonString());
        concluido["sucesso"]!.GetValue<bool>().Should().BeTrue(concluido.ToJsonString());
        return concluido;
    }

    [Fact]
    public async Task ReembolsoEmDespesaRecorrente_GeraEmTodasAsOcorrencias_EnaProximaDoHorizonte_SemDuplicar()
    {
        var (scope, f) = await PrepararAsync();
        await using (scope)
        {
            using var client = Factory.CreateClient();
            var origem = await CriarDespesaRecorrenteAsync(client, f);
            var (ocorrencias, _) = await LerAsync();
            ocorrencias.Should().HaveCountGreaterThan(1);

            var criado = await CriarReembolsoAsync(client, ReembolsoPayload(f, origem));
            criado.Recorrente.Should().BeTrue();
            criado.RegraRecorrenciaId.Should().NotBeNull();

            var (_, reembolsos) = await LerAsync();
            reembolsos.Should().HaveCount(ocorrencias.Count);
            reembolsos.Select(r => r.ContaVinculadaId).Should().BeEquivalentTo(ocorrencias.Select(o => (Guid?)o.Id));
            reembolsos.Should().OnlyContain(r => r.ValorLiquido == 272.00m, "valor do reembolso independe da despesa (271,90)");
            reembolsos.Should().OnlyContain(r => r.RecebedorId == f.RecebedorId && r.PagadorId == f.PagadorId,
                "recebedor diferente do responsável da despesa é preservado");
            reembolsos.Should().OnlyContain(r => r.DataVencimento.Day == 15 && r.GrupoReembolsoId == criado.GrupoReembolsoId);
            reembolsos[0].StatusContaId.Should().Be(StatusConta.PendenteId);
            reembolsos.Skip(1).Should().OnlyContain(r => r.StatusContaId == StatusConta.FuturoId);

            // Horizonte gera a próxima ocorrência: ela nasce com o reembolso.
            var ate = ocorrencias[^1].DataVencimento.AddMonths(1);
            (await GerarAteAsync(ate)).Should().Be(1);
            var (ocorrencias2, reembolsos2) = await LerAsync();
            reembolsos2.Should().HaveCount(ocorrencias2.Count).And.HaveCount(ocorrencias.Count + 1);
            reembolsos2[^1].DataVencimento.Should().Be(new DateOnly(ate.Year, ate.Month, 15));

            // Rodar de novo não duplica.
            (await GerarAteAsync(ate)).Should().Be(0);
            (await LerAsync()).Reembolsos.Should().HaveCount(reembolsos2.Count);

            // Detalhe da despesa e tela de recorrências mostram o reembolso recorrente.
            var recorrencia = await client.GetFromJsonAsync<JsonElement>($"/api/v1/recorrencias/{criado.RegraRecorrenciaId}");
            recorrencia.GetProperty("reembolsoRecorrente").GetProperty("valorTotal").GetDecimal().Should().Be(272.00m);
            recorrencia.GetProperty("reembolsoRecorrente").GetProperty("diaVencimento").GetInt32().Should().Be(15);
        }
    }

    [Fact]
    public async Task ReembolsoSoEstaOcorrencia_GeraUmSo()
    {
        var (scope, f) = await PrepararAsync();
        await using (scope)
        {
            using var client = Factory.CreateClient();
            var origem = await CriarDespesaRecorrenteAsync(client, f);
            var criado = await CriarReembolsoAsync(client, ReembolsoPayload(f, origem, aplicar: false));
            criado.Recorrente.Should().BeFalse();
            (await LerAsync()).Reembolsos.Should().HaveCount(1);
        }
    }

    [Fact]
    public async Task CancelarReembolsoRecorrente_MantemLiquidado_CancelaFuturos_EParaDeGerar()
    {
        var (scope, f) = await PrepararAsync();
        await using (scope)
        {
            using var client = Factory.CreateClient();
            var origem = await CriarDespesaRecorrenteAsync(client, f);
            var criado = await CriarReembolsoAsync(client, ReembolsoPayload(f, origem));
            var (ocorrencias, reembolsos) = await LerAsync();
            await LiquidarAsync(reembolsos[0].Id, f.ContaBancariaId);

            var resp = await client.PostAsync($"/api/v1/reembolsos/{criado.GrupoReembolsoId}/cancelar", null);
            resp.StatusCode.Should().Be(HttpStatusCode.OK, await resp.Content.ReadAsStringAsync());
            var cancelado = (await resp.Content.ReadFromJsonAsync<CancelarReembolsoResponse>(Json))!;
            cancelado.Recorrente.Should().BeTrue();
            cancelado.ContasReceberMantidas.Should().Be(1);
            cancelado.ContasReceberCanceladas.Should().Be(reembolsos.Count - 1);

            var (_, depois) = await LerAsync();
            depois[0].StatusContaId.Should().Be(StatusConta.LiquidadaId);
            depois.Skip(1).Should().OnlyContain(r => r.StatusContaId == StatusConta.CanceladaId);

            await GerarAteAsync(ocorrencias[^1].DataVencimento.AddMonths(1));
            (await LerAsync()).Reembolsos.Should().HaveCount(depois.Count, "sem modelo, ocorrência nova não ganha reembolso");
        }
    }

    [Fact]
    public async Task EncerrarRecorrenciaDaDespesa_CancelaReembolsosFuturosEmAberto()
    {
        var (scope, f) = await PrepararAsync();
        await using (scope)
        {
            using var client = Factory.CreateClient();
            var origem = await CriarDespesaRecorrenteAsync(client, f);
            await CriarReembolsoAsync(client, ReembolsoPayload(f, origem));

            var fimMes = MesAtualDia(1).AddMonths(1).AddDays(-1);
            var resp = await client.PostAsJsonAsync($"/api/v1/contas-pagar/{origem}/encerrar-recorrencia",
                new { dataFim = fimMes.ToString("yyyy-MM-dd") });
            resp.StatusCode.Should().Be(HttpStatusCode.OK, await resp.Content.ReadAsStringAsync());

            var (_, reembolsos) = await LerAsync();
            reembolsos[0].StatusContaId.Should().Be(StatusConta.PendenteId);
            reembolsos.Skip(1).Should().OnlyContain(r => r.StatusContaId == StatusConta.CanceladaId);
        }
    }

    [Fact]
    public async Task Regressao_ReembolsoParcelado11x_Gera11()
    {
        var (scope, f) = await PrepararAsync();
        await using (scope)
        {
            using var client = Factory.CreateClient();
            var resp = await client.PostAsJsonAsync("/api/v1/contas-pagar", new
            {
                dataEmissao = DatasNegocio.Hoje.ToString("yyyy-MM-dd"), pagadorId = f.MembroId, recebedorId = f.RecebedorId,
                dataVencimento = MesAtualDia(20).ToString("yyyy-MM-dd"), formaPagamentoId = f.FormaPagamentoManualId,
                valorOriginal = 1100m, quantidadeParcelas = 11, descricao = "Geladeira",
                rateios = new[] { new { contaGerencialId = f.ContaGerencialDespesaId, valor = 1100m } }
            });
            resp.StatusCode.Should().Be(HttpStatusCode.Created, await resp.Content.ReadAsStringAsync());
            var origem = (await resp.Content.ReadFromJsonAsync<IdPayload>())!.Id;

            var criado = await CriarReembolsoAsync(client, new
            {
                contaOrigemId = origem, parcelarIgual = true, valorTotal = 1100m,
                pagadoresIds = new[] { f.PagadorId }, formaPagamentoId = f.FormaPagamentoManualId,
                descricao = "Reembolso geladeira",
                rateios = new[] { new { contaGerencialId = f.ContaGerencialReceitaId, valor = 1100m } }
            });
            criado.Recorrente.Should().BeFalse();
            criado.ContasReceber.Should().HaveCount(11);
            criado.ContasReceber.Count(c => c.StatusContaId == StatusConta.PendenteId).Should().Be(1);
            criado.ContasReceber.Count(c => c.StatusContaId == StatusConta.FuturoId).Should().Be(10);
        }
    }

    [Fact]
    public async Task Backfill_AplicarNaRecorrencia_GeraOsQueFaltam_EIdempotente()
    {
        var (scope, f) = await PrepararAsync();
        await using (scope)
        {
            using var client = Factory.CreateClient();
            var origem = await CriarDespesaRecorrenteAsync(client, f);
            var avulso = await CriarReembolsoAsync(client, ReembolsoPayload(f, origem, aplicar: false));
            var (ocorrencias, _) = await LerAsync();

            var resp = await client.PostAsync($"/api/v1/reembolsos/{avulso.GrupoReembolsoId}/aplicar-recorrencia", null);
            resp.StatusCode.Should().Be(HttpStatusCode.OK, await resp.Content.ReadAsStringAsync());
            var aplicado = (await resp.Content.ReadFromJsonAsync<CriarReembolsoContaPagarResponse>(Json))!;
            aplicado.Recorrente.Should().BeTrue();
            aplicado.ContasReceber.Should().HaveCount(ocorrencias.Count - 1, "a ocorrência de origem já tinha o reembolso");

            var (_, reembolsos) = await LerAsync();
            reembolsos.Should().HaveCount(ocorrencias.Count);
            reembolsos.Should().OnlyContain(r => r.ValorLiquido == 272.00m && r.RecebedorId == f.RecebedorId &&
                                                r.PagadorId == f.PagadorId && r.DataVencimento.Day == 15 &&
                                                r.GrupoReembolsoId == avulso.GrupoReembolsoId);

            var denovo = await client.PostAsync($"/api/v1/reembolsos/{avulso.GrupoReembolsoId}/aplicar-recorrencia", null);
            (await denovo.Content.ReadFromJsonAsync<CriarReembolsoContaPagarResponse>(Json))!.ContasReceber.Should().BeEmpty();
            (await LerAsync()).Reembolsos.Should().HaveCount(ocorrencias.Count);

            (await client.PostAsync($"/api/v1/reembolsos/{Guid.NewGuid()}/aplicar-recorrencia", null))
                .StatusCode.Should().Be(HttpStatusCode.NotFound);
        }
    }

    [Fact]
    public async Task EditarEstaEFuturas_PropagaValorEDia_LiquidadoNaoMuda_ModeloValeParaAsNovas()
    {
        var (scope, f) = await PrepararAsync();
        await using (scope)
        {
            using var client = Factory.CreateClient();
            var origem = await CriarDespesaRecorrenteAsync(client, f);
            var criado = await CriarReembolsoAsync(client, ReembolsoPayload(f, origem));
            var (ocorrencias, reembolsos) = await LerAsync();
            reembolsos.Should().HaveCountGreaterThan(3);
            await LiquidarAsync(reembolsos[2].Id, f.ContaBancariaId);

            var request = new { contaReceberId = reembolsos[1].Id, escopo = "EstaEFuturas", valor = 300m, diaVencimento = 31 };
            var previaResp = await client.PostAsJsonAsync($"/api/v1/reembolsos/{criado.GrupoReembolsoId}/recorrencia/previa", request);
            previaResp.StatusCode.Should().Be(HttpStatusCode.OK, await previaResp.Content.ReadAsStringAsync());
            var previa = (await previaResp.Content.ReadFromJsonAsync<PropagacaoReembolsoResponse>(Json))!;
            previa.Aplicada.Should().BeFalse();
            previa.TotalAlteradas.Should().Be(reembolsos.Count - 2);
            previa.LiquidadasIgnoradas.Should().Be(1);
            (await LerAsync()).Reembolsos[1].ValorLiquido.Should().Be(272.00m, "a prévia não grava");

            var aplicada = (await (await client.PostAsJsonAsync(
                $"/api/v1/reembolsos/{criado.GrupoReembolsoId}/recorrencia/propagar", request))
                .Content.ReadFromJsonAsync<PropagacaoReembolsoResponse>(Json))!;
            aplicada.Aplicada.Should().BeTrue();
            aplicada.Itens.Select(i => i.ContaReceberId).Should().Equal(previa.Itens.Select(i => i.ContaReceberId));

            var (_, depois) = await LerAsync();
            depois[0].ValorLiquido.Should().Be(272.00m, "anterior à conta editada");
            depois[2].ValorLiquido.Should().Be(272.00m, "liquidado nunca muda");
            depois[2].DataVencimento.Day.Should().Be(15);
            foreach (var r in depois.Where((_, i) => i == 1 || i > 2))
            {
                r.ValorLiquido.Should().Be(300m);
                r.DataVencimento.Day.Should().Be(Math.Min(31, DateTime.DaysInMonth(r.DataVencimento.Year, r.DataVencimento.Month)),
                    "dia 31 vira o último dia nos meses curtos (fevereiro inclusive)");
            }

            // Despesa não muda.
            (await LerAsync()).Ocorrencias.Should().OnlyContain(o => o.ValorLiquido == 271.90m);

            // Próxima ocorrência gerada nasce com o modelo novo.
            var ate = ocorrencias[^1].DataVencimento.AddMonths(1);
            await GerarAteAsync(ate);
            var nova = (await LerAsync()).Reembolsos[^1];
            nova.ValorLiquido.Should().Be(300m);
            nova.DataVencimento.Day.Should().Be(Math.Min(31, DateTime.DaysInMonth(ate.Year, ate.Month)));
        }
    }

    [Fact]
    public async Task EditarSoEsta_MudaSoUma_EFuturaEditadaAparecemComoSobrescrita()
    {
        var (scope, f) = await PrepararAsync();
        await using (scope)
        {
            using var client = Factory.CreateClient();
            var origem = await CriarDespesaRecorrenteAsync(client, f);
            var criado = await CriarReembolsoAsync(client, ReembolsoPayload(f, origem));
            var (_, reembolsos) = await LerAsync();

            var soEsta = await client.PostAsJsonAsync($"/api/v1/reembolsos/{criado.GrupoReembolsoId}/recorrencia/propagar",
                new { contaReceberId = reembolsos[2].Id, escopo = "SoEsta", valor = 250m });
            soEsta.StatusCode.Should().Be(HttpStatusCode.OK, await soEsta.Content.ReadAsStringAsync());

            var (_, depois) = await LerAsync();
            depois.Where((_, i) => i != 2).Should().OnlyContain(r => r.ValorLiquido == 272.00m);
            depois[2].ValorLiquido.Should().Be(250m);

            var previa = (await (await client.PostAsJsonAsync($"/api/v1/reembolsos/{criado.GrupoReembolsoId}/recorrencia/previa",
                    new { contaReceberId = reembolsos[1].Id, escopo = "EstaEFuturas", recebedorId = f.PagadorId }))
                .Content.ReadFromJsonAsync<PropagacaoReembolsoResponse>(Json))!;
            previa.Itens.Single(i => i.ContaReceberId == reembolsos[2].Id).EditadaIndividualmente.Should().BeTrue();
            previa.Itens.Where(i => i.ContaReceberId != reembolsos[2].Id).Should().OnlyContain(i => !i.EditadaIndividualmente);
            previa.Resumo.Should().Contain("editada individualmente, será sobrescrita");

            (await client.PostAsJsonAsync($"/api/v1/reembolsos/{criado.GrupoReembolsoId}/recorrencia/previa",
                    new { contaReceberId = reembolsos[1].Id, escopo = "Outro" }))
                .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        }
    }

    [Fact]
    public async Task Mcp_CriarReembolsoRecorrente_EEditar_ResumoIgualAoDaTela()
    {
        var (scope, f) = await PrepararAsync();
        await using (scope)
        {
            using var client = Factory.CreateClient();
            var origem = await CriarDespesaRecorrenteAsync(client, f);
            var (ocorrencias, _) = await LerAsync();

            var argumentos = new
            {
                contaOrigemId = origem, valorTotal = 272.00m, pagadoresIds = new[] { f.PagadorId },
                formaPagamentoId = f.FormaPagamentoManualId, dataVencimento = MesAtualDia(15).ToString("yyyy-MM-dd"),
                descricao = "Reembolso Nextfit", recebedorId = f.RecebedorId.ToString(),
                rateios = new[] { new { contaGerencialId = f.ContaGerencialReceitaId, valor = 272.00m } }
            };
            var resumo = await ChamarAsync(scope.ServiceProvider, "criar_reembolso", argumentos);
            Status(resumo).Should().Be("aguardando_confirmacao", resumo.ToJsonString());
            var texto = resumo.ToJsonString();
            texto.Should().Contain("RECORRENTE");
            texto.Should().Contain($"{ocorrencias.Count} reembolso(s)");
            texto.Should().Contain($"1 Pendente e {ocorrencias.Count - 1} Futuro");
            (await LerAsync()).Reembolsos.Should().BeEmpty("a prévia não grava");

            await using (var conf = NovoEscopo())
                await ConfirmarFerramentaAsync(conf.ServiceProvider, "criar_reembolso", argumentos);
            var (_, reembolsos) = await LerAsync();
            reembolsos.Should().HaveCount(ocorrencias.Count);
            var grupo = reembolsos[0].GrupoReembolsoId!.Value;

            var previaTela = (await (await client.PostAsJsonAsync($"/api/v1/reembolsos/{grupo}/recorrencia/previa",
                    new { contaReceberId = reembolsos[1].Id, escopo = "EstaEFuturas", valor = 280m }))
                .Content.ReadFromJsonAsync<PropagacaoReembolsoResponse>(Json))!;

            await using var mcp = NovoEscopo();
            var editar = await ChamarAsync(mcp.ServiceProvider, "gerenciar_reembolso_recorrente", new
            {
                acao = "editar", contaReceberId = reembolsos[1].Id.ToString(), escopo = "EstaEFuturas", valor = 280m
            });
            Status(editar).Should().Be("aguardando_confirmacao", editar.ToJsonString());
            editar.ToJsonString().Should().Contain(JsonSerializer.Serialize(previaTela.Resumo)[1..^1]);

            await using var semEscopo = NovoEscopo();
            var faltaEscopo = await ChamarAsync(semEscopo.ServiceProvider, "gerenciar_reembolso_recorrente", new
            {
                acao = "editar", contaReceberId = reembolsos[1].Id.ToString(), valor = 280m
            });
            faltaEscopo.ToJsonString().Should().Contain("SoEsta");
        }
    }

    [Fact]
    public async Task Mcp_AplicarNaRecorrencia_Backfill()
    {
        var (scope, f) = await PrepararAsync();
        await using (scope)
        {
            using var client = Factory.CreateClient();
            var origem = await CriarDespesaRecorrenteAsync(client, f);
            var avulso = await CriarReembolsoAsync(client, ReembolsoPayload(f, origem, aplicar: false));
            var (ocorrencias, _) = await LerAsync();

            var concluido = await ConfirmarFerramentaAsync(scope.ServiceProvider, "gerenciar_reembolso_recorrente",
                new { acao = "aplicar_na_recorrencia", lancamentoId = origem.ToString() });
            concluido.ToJsonString().Should().Contain(avulso.GrupoReembolsoId.ToString());
            (await LerAsync()).Reembolsos.Should().HaveCount(ocorrencias.Count);
        }
    }

    [Fact]
    public async Task TelaDeRecorrencias_MostraReembolsoComoReceita_LigadoADespesa_EMcpIgual()
    {
        var (scope, f) = await PrepararAsync();
        await using (scope)
        {
            using var client = Factory.CreateClient();
            var origem = await CriarDespesaRecorrenteAsync(client, f);
            var criado = await CriarReembolsoAsync(client, ReembolsoPayload(f, origem));

            var lista = JsonNode.Parse(await client.GetStringAsync("/api/v1/recorrencias?pageSize=50"))!["items"]!.AsArray();
            var despesa = lista.Single(x => x!["contaOrigemTipo"]!.GetValue<string>() == "ContaPagar")!;
            var reembolso = lista.Single(x => x!["contaOrigemTipo"]!.GetValue<string>() == "ReembolsoRecorrente")!;
            despesa["descricao"]!.GetValue<string>().Should().Be("Nextfit");
            despesa["valorLiquido"]!.GetValue<decimal>().Should().Be(271.90m);
            despesa["reembolsoRecorrente"]!["grupoReembolsoId"]!.GetValue<Guid>().Should().Be(criado.GrupoReembolsoId);
            reembolso["id"]!.GetValue<Guid>().Should().Be(criado.GrupoReembolsoId);
            reembolso["descricao"]!.GetValue<string>().Should().Be("Reembolso Nextfit");
            reembolso["valorLiquido"]!.GetValue<decimal>().Should().Be(272.00m);
            reembolso["diaOrdemMensal"]!.GetValue<int>().Should().Be(15);
            reembolso["recorrenciaDespesaId"]!.GetValue<Guid>().Should().Be(despesa["id"]!.GetValue<Guid>());
            reembolso["recorrenciaDespesaDescricao"]!.GetValue<string>().Should().Be("Nextfit");
            reembolso["pessoaSecundariaId"]!.GetValue<Guid>().Should().Be(f.RecebedorId);
            reembolso["dataFim"].Should().NotBeNull();

            // Filtro "Pagar" esconde; busca pela despesa de origem acha o reembolso.
            var soPagar = JsonNode.Parse(await client.GetStringAsync("/api/v1/recorrencias?tipo=Pagar"))!["items"]!.AsArray();
            soPagar.Should().OnlyContain(x => x!["contaOrigemTipo"]!.GetValue<string>() == "ContaPagar");
            var inativas = JsonNode.Parse(await client.GetStringAsync("/api/v1/recorrencias?ativa=false"))!["items"]!.AsArray();
            inativas.Should().BeEmpty();

            var detalhe = await client.GetFromJsonAsync<ReembolsoRecorrenteDetalheResponse>(
                $"/api/v1/reembolsos/{criado.GrupoReembolsoId}/recorrencia", Json);
            var (ocorrencias, reembolsos) = await LerAsync();
            detalhe!.RecorrenciaDespesaDescricao.Should().Be("Nextfit");
            detalhe.Ocorrencias.Should().HaveCount(reembolsos.Count);
            detalhe.ProximaContaEmAbertoId.Should().Be(reembolsos[0].Id);
            detalhe.DataInicio.Should().Be(reembolsos[0].DataVencimento);
            detalhe.DataFim.Should().Be(reembolsos[^1].DataVencimento);
            (await client.GetAsync($"/api/v1/reembolsos/{Guid.NewGuid()}/recorrencia")).StatusCode.Should().Be(HttpStatusCode.NotFound);

            var mcp = await ChamarAsync(scope.ServiceProvider, "listar_recorrencias", new { });
            var itens = mcp["recorrencias"]!.AsArray();
            var mcpReembolso = itens.Single(x => x!["categoria"]?.GetValue<string>() == "ReembolsoRecorrente")!;
            mcpReembolso["tipo"]!.GetValue<string>().Should().Be("Receber");
            mcpReembolso["valor"]!.GetValue<decimal>().Should().Be(272.00m);
            mcpReembolso["diaVencimento"]!.GetValue<int>().Should().Be(15);
            mcpReembolso["recorrenciaDespesaId"]!.GetValue<Guid>().Should().Be(despesa["id"]!.GetValue<Guid>());
            mcpReembolso["ocorrencias"]!.AsArray().Should().HaveCount(ocorrencias.Count);
            itens.Single(x => x!["tipo"]!.GetValue<string>() == "Pagar")!["reembolsoRecorrente"]!["grupoReembolsoId"]!
                .GetValue<Guid>().Should().Be(criado.GrupoReembolsoId);
            (await ChamarAsync(scope.ServiceProvider, "listar_recorrencias", new { tipo = "pagar" }))["recorrencias"]!.AsArray()
                .Should().HaveCount(1);

            // Cancelar os futuros em aberto: some do mapa (tela e MCP).
            (await client.PostAsync($"/api/v1/reembolsos/{criado.GrupoReembolsoId}/cancelar", null)).EnsureSuccessStatusCode();
            JsonNode.Parse(await client.GetStringAsync("/api/v1/recorrencias"))!["items"]!.AsArray()
                .Should().OnlyContain(x => x!["contaOrigemTipo"]!.GetValue<string>() == "ContaPagar");
        }
    }

    [Fact]
    public async Task FluxoDeCaixa_ReembolsoRecorrenteEntraUmaVez_NoMesGeradoENoProjetado()
    {
        var (scope, f) = await PrepararAsync();
        await using (scope)
        {
            using var client = Factory.CreateClient();
            var origem = await CriarDespesaRecorrenteAsync(client, f);
            await CriarReembolsoAsync(client, ReembolsoPayload(f, origem));
            var (ocorrencias, _) = await LerAsync();
            var ultimaGerada = ocorrencias[^1].DataVencimento;

            async Task<(decimal Entrada15, decimal Saida20)> MesAsync(DateOnly mes)
            {
                var r = await client.GetFromJsonAsync<JsonNode>(
                    $"/api/v1/dashboard/fluxo-caixa?mesReferencia={mes:yyyy-MM}&visao=Caixa");
                var dias = r!["itens"]!.AsArray();
                decimal Valor(int dia, string campo) => dias
                    .Single(d => DateOnly.Parse(d!["data"]!.GetValue<string>()) == new DateOnly(mes.Year, mes.Month, dia))!
                    [campo]!.GetValue<decimal>();
                return (Valor(15, "entradasPrevistas"), Valor(20, "saidasPrevistas"));
            }

            // Mês já gerado: a conta a receber do reembolso conta uma vez (a regra não projeta de novo).
            var gerado = await MesAsync(ultimaGerada);
            gerado.Entrada15.Should().Be(272.00m);
            gerado.Saida20.Should().Be(271.90m);

            // Mês além do horizonte: a despesa projetada traz a entrada do reembolso, uma vez.
            var projetado = await MesAsync(ultimaGerada.AddMonths(3));
            projetado.Entrada15.Should().Be(272.00m);
            projetado.Saida20.Should().Be(271.90m);
        }
    }
}
