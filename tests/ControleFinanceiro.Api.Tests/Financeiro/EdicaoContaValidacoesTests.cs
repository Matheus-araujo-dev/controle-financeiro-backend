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

    // ---- Review #394: data efetiva da baixa automática na edição ----
    // Data efetiva = (liquidação informada ?? emissão) + deslocamento da parcela (n-1 meses).

    private async Task<(Guid Parcela2Id, ContaPagarDetalheResponse Parcela2)> CriarParceladaComParcela2Async(
        HttpClient client, IServiceProvider sp, FinancialFixtureSeed.FixtureIds f, string descricao, DateOnly emissao)
    {
        var corpo = new
        {
            dataEmissao = Data(emissao),
            recebedorId = f.RecebedorId,
            dataVencimento = Data(emissao.AddDays(10)),
            formaPagamentoId = f.FormaPagamentoManualId,
            valorOriginal = 400m,
            quantidadeParcelas = 2,
            descricao,
            rateios = new[] { new { contaGerencialId = f.ContaGerencialDespesaId, valor = 400m } }
        };
        await CriarPagarAsync(client, corpo);
        var db = sp.GetRequiredService<IAppDbContext>();
        var id2 = await db.ContasPagar.AsNoTracking()
            .Where(c => c.Descricao.StartsWith(descricao) && c.NumeroParcela == 2).Select(c => c.Id).SingleAsync();
        return (id2, await client.ObterAsync<ContaPagarDetalheResponse>($"/api/v1/contas-pagar/{id2}"));
    }

    [Fact]
    public async Task Editar_BaixaAutomatica_DataEfetivaFutura_Recusa400_ENaoLiquida()
    {
        var (scope, f) = await PrepararAsync();
        await using (scope)
        {
            using var client = Factory.CreateClient();
            // Emissão hoje, parcela 2: data efetiva = hoje + 1 mês (futura).
            var (id, conta) = await CriarParceladaComParcela2Async(client, scope.ServiceProvider, f, "Baixa auto futura", Hoje);

            var edicao = EdicaoPagar(conta, f) with { FormaPagamentoId = f.FormaPagamentoAutoId, ContaBancariaId = f.ContaBancariaId };
            var resposta = await client.PutAsJsonAsync($"/api/v1/contas-pagar/{id}", edicao, ApiTestClient.Json);

            resposta.StatusCode.Should().Be(HttpStatusCode.BadRequest, await resposta.Content.ReadAsStringAsync());
            (await resposta.Content.ReadAsStringAsync()).Should().Contain(RegrasLancamentoConta.MensagemPagamentoFuturo);
            var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
            var salva = await db.ContasPagar.AsNoTracking().SingleAsync(c => c.Id == id);
            salva.StatusContaId.Should().NotBe(StatusConta.LiquidadaId);
            salva.FormaPagamentoId.Should().Be(f.FormaPagamentoManualId, "a edição recusada não grava nada");
            (await db.MovimentacoesFinanceiras.AsNoTracking().AnyAsync(m => m.ContaPagarId == id)).Should().BeFalse();
        }
    }

    [Fact]
    public async Task Editar_BaixaAutomatica_DataEfetivaPassadaOuHoje_Aceita()
    {
        var (scope, f) = await PrepararAsync();
        await using (scope)
        {
            using var client = Factory.CreateClient();
            // Emissão há 2 meses, parcela 2: data efetiva = há 1 mês (passada).
            var (idPassada, passada) = await CriarParceladaComParcela2Async(client, scope.ServiceProvider, f, "Baixa auto passada", Hoje.AddMonths(-2));
            var r1 = await client.PutAsJsonAsync($"/api/v1/contas-pagar/{idPassada}",
                EdicaoPagar(passada, f) with { FormaPagamentoId = f.FormaPagamentoAutoId, ContaBancariaId = f.ContaBancariaId }, ApiTestClient.Json);
            r1.StatusCode.Should().Be(HttpStatusCode.OK, await r1.Content.ReadAsStringAsync());

            // Liquidação informada há 1 mês, parcela 2: data efetiva = hoje.
            var (idHoje, hoje) = await CriarParceladaComParcela2Async(client, scope.ServiceProvider, f, "Baixa auto hoje", Hoje.AddMonths(-1));
            var r2 = await client.PutAsJsonAsync($"/api/v1/contas-pagar/{idHoje}",
                EdicaoPagar(hoje, f, dataLiquidacao: Hoje.AddMonths(-1)) with { FormaPagamentoId = f.FormaPagamentoAutoId }, ApiTestClient.Json);
            r2.StatusCode.Should().Be(HttpStatusCode.OK, await r2.Content.ReadAsStringAsync());

            var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
            (await db.ContasPagar.AsNoTracking().Where(c => c.Id == idPassada || c.Id == idHoje).Select(c => c.StatusContaId).ToListAsync())
                .Should().OnlyContain(s => s == StatusConta.LiquidadaId);
        }
    }

    private async Task<(Guid Id, AtualizarContaReceberRequest Edicao)> CriarReceberParcela2Async(
        HttpClient client, IServiceProvider sp, FinancialFixtureSeed.FixtureIds f, string descricao, DateOnly emissao)
    {
        var criada = await client.PostAsJsonAsync("/api/v1/contas-receber", new
        {
            dataEmissao = Data(emissao),
            pagadorId = f.PagadorId,
            dataVencimento = Data(emissao.AddDays(10)),
            formaPagamentoId = f.FormaPagamentoManualId,
            valorOriginal = 400m,
            quantidadeParcelas = 2,
            descricao,
            rateios = new[] { new { contaGerencialId = f.ContaGerencialReceitaId, valor = 400m } }
        });
        criada.StatusCode.Should().Be(HttpStatusCode.Created, await criada.Content.ReadAsStringAsync());
        var db = sp.GetRequiredService<IAppDbContext>();
        var id = await db.ContasReceber.AsNoTracking()
            .Where(c => c.Descricao.StartsWith(descricao) && c.NumeroParcela == 2).Select(c => c.Id).SingleAsync();
        var c = await client.ObterAsync<ContaReceberDetalheResponse>($"/api/v1/contas-receber/{id}");
        return (id, new AtualizarContaReceberRequest(
            c.Id, c.NumeroDocumento, c.DataEmissao, c.RecebedorId, c.PagadorId, c.DataVencimento, f.FormaPagamentoAutoId,
            c.CartaoId, f.ContaBancariaId, null, c.ValorOriginal, c.ValorDesconto, c.ValorJuros, c.ValorMulta,
            c.QuantidadeParcelas, c.Descricao, c.Observacao,
            [new RateioRequest(f.ContaGerencialReceitaId, c.ValorLiquido)], Recorrencia: null));
    }

    [Fact]
    public async Task EditarContaReceber_BaixaAutomatica_DataEfetivaFutura_Recusa400_ENaoLiquida()
    {
        var (scope, f) = await PrepararAsync();
        await using (scope)
        {
            using var client = Factory.CreateClient();
            var (id, edicao) = await CriarReceberParcela2Async(client, scope.ServiceProvider, f, "Receber auto futura", Hoje);

            var resposta = await client.PutAsJsonAsync($"/api/v1/contas-receber/{id}", edicao, ApiTestClient.Json);

            resposta.StatusCode.Should().Be(HttpStatusCode.BadRequest, await resposta.Content.ReadAsStringAsync());
            (await resposta.Content.ReadAsStringAsync()).Should().Contain(RegrasLancamentoConta.MensagemRecebimentoFuturo);
            var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
            var salva = await db.ContasReceber.AsNoTracking().SingleAsync(c => c.Id == id);
            salva.StatusContaId.Should().NotBe(StatusConta.LiquidadaId);
            salva.FormaPagamentoId.Should().Be(f.FormaPagamentoManualId, "a edição recusada não grava nada");
            (await db.MovimentacoesFinanceiras.AsNoTracking().AnyAsync(m => m.ContaReceberId == id)).Should().BeFalse();
        }
    }

    [Fact]
    public async Task EditarContaReceber_BaixaAutomatica_DataEfetivaPassadaOuHoje_Aceita()
    {
        var (scope, f) = await PrepararAsync();
        await using (scope)
        {
            using var client = Factory.CreateClient();
            var (idPassada, passada) = await CriarReceberParcela2Async(client, scope.ServiceProvider, f, "Receber auto passada", Hoje.AddMonths(-2));
            var r1 = await client.PutAsJsonAsync($"/api/v1/contas-receber/{idPassada}", passada, ApiTestClient.Json);
            r1.StatusCode.Should().Be(HttpStatusCode.OK, await r1.Content.ReadAsStringAsync());

            var (idHoje, hoje) = await CriarReceberParcela2Async(client, scope.ServiceProvider, f, "Receber auto hoje", Hoje.AddMonths(-1));
            var r2 = await client.PutAsJsonAsync($"/api/v1/contas-receber/{idHoje}",
                hoje with { DataLiquidacao = Hoje.AddMonths(-1) }, ApiTestClient.Json);
            r2.StatusCode.Should().Be(HttpStatusCode.OK, await r2.Content.ReadAsStringAsync());

            var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
            (await db.ContasReceber.AsNoTracking().Where(c => c.Id == idPassada || c.Id == idHoje).Select(c => c.StatusContaId).ToListAsync())
                .Should().HaveCount(2).And.OnlyContain(s => s == StatusConta.LiquidadaId);
        }
    }

    // ---- Review #394: alterar-futuras com data de liquidação futura ----

    [Fact]
    public async Task AlterarFuturas_ContaPagar_ComDataDeLiquidacaoFutura_Recusa400_ENadaMuda()
    {
        var (scope, f) = await PrepararAsync();
        await using (scope)
        {
            using var client = Factory.CreateClient();
            var conta = await client.CriarContaPagarAsync(ApiTestClient.NovaContaPagar(
                f, 99.90m, Hoje, Hoje.AddDays(5), "Assinatura futura",
                recorrencia: new RecorrenciaConfigRequest(
                    ControleFinanceiro.Contracts.Financeiro.Common.TipoPeriodicidadeRecorrencia.Mensal, ControleFinanceiro.Contracts.Financeiro.Common.TipoDiaRecorrencia.DiaFixo, Hoje.AddDays(5).Day,
                    DataInicio: null, DataFim: Hoje.AddMonths(6),
                    PermiteEdicaoOcorrenciaIndividual: true, Observacao: null)));

            var resposta = await client.PostAsJsonAsync($"/api/v1/contas-pagar/{conta.Id}/alterar-futuras", new
            {
                id = conta.Id,
                dataEmissao = Data(Hoje),
                recebedorId = f.RecebedorId,
                dataVencimento = Data(Hoje.AddDays(5)),
                formaPagamentoId = f.FormaPagamentoManualId,
                contaBancariaId = f.ContaBancariaId,
                dataLiquidacao = Data(Hoje.AddDays(1)),
                valorOriginal = 120m, valorDesconto = 0m, valorJuros = 0m, valorMulta = 0m,
                quantidadeParcelas = 1,
                descricao = "Assinatura reajustada",
                rateios = new[] { new { contaGerencialId = f.ContaGerencialDespesaId, valor = 120m } }
            });

            resposta.StatusCode.Should().Be(HttpStatusCode.BadRequest, await resposta.Content.ReadAsStringAsync());
            (await resposta.Content.ReadAsStringAsync()).Should().Contain(RegrasLancamentoConta.MensagemPagamentoFuturo);
            var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
            var contas = await db.ContasPagar.AsNoTracking().Where(c => c.Descricao.StartsWith("Assinatura")).ToListAsync();
            contas.Should().NotBeEmpty().And.OnlyContain(c => c.Descricao == "Assinatura futura" && c.ValorOriginal == 99.90m
                && c.StatusContaId != StatusConta.LiquidadaId);
        }
    }

    [Fact]
    public async Task AlterarFuturas_ContaReceber_ComDataDeRecebimentoFutura_Recusa400_ENadaMuda()
    {
        var (scope, f) = await PrepararAsync();
        await using (scope)
        {
            using var client = Factory.CreateClient();
            var criada = await client.PostAsJsonAsync("/api/v1/contas-receber", new
            {
                dataEmissao = Data(Hoje),
                pagadorId = f.PagadorId,
                recebedorId = (Guid?)f.MembroId,
                dataVencimento = Data(Hoje.AddDays(5)),
                formaPagamentoId = f.FormaPagamentoManualId,
                valorOriginal = 1200m, valorDesconto = 0m, valorJuros = 0m, valorMulta = 0m,
                quantidadeParcelas = 1,
                descricao = "Mensalidade futura",
                rateios = new[] { new { contaGerencialId = f.ContaGerencialReceitaId, valor = 1200m } },
                recorrencia = new
                {
                    tipoPeriodicidade = "Mensal", tipoDia = "DiaFixo", diaOrdemMensal = Hoje.AddDays(5).Day,
                    dataInicio = (string?)null, dataFim = Data(Hoje.AddMonths(6)),
                    permiteEdicaoOcorrenciaIndividual = false, observacao = (string?)null
                }
            });
            criada.StatusCode.Should().Be(HttpStatusCode.Created, await criada.Content.ReadAsStringAsync());
            var id = (await criada.Content.ReadFromJsonAsync<JsonObject>())!["id"]!.GetValue<Guid>();

            var resposta = await client.PostAsJsonAsync($"/api/v1/contas-receber/{id}/alterar-futuras", new
            {
                id,
                dataEmissao = Data(Hoje),
                pagadorId = f.PagadorId,
                recebedorId = (Guid?)f.MembroId,
                dataVencimento = Data(Hoje.AddDays(5)),
                formaPagamentoId = f.FormaPagamentoManualId,
                contaBancariaId = f.ContaBancariaId,
                dataLiquidacao = Data(Hoje.AddDays(1)),
                valorOriginal = 1500m, valorDesconto = 0m, valorJuros = 0m, valorMulta = 0m,
                quantidadeParcelas = 1,
                descricao = "Mensalidade reajustada",
                rateios = new[] { new { contaGerencialId = f.ContaGerencialReceitaId, valor = 1500m } }
            });

            resposta.StatusCode.Should().Be(HttpStatusCode.BadRequest, await resposta.Content.ReadAsStringAsync());
            (await resposta.Content.ReadAsStringAsync()).Should().Contain(RegrasLancamentoConta.MensagemRecebimentoFuturo);
            var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
            var contas = await db.ContasReceber.AsNoTracking().Where(c => c.Descricao.StartsWith("Mensalidade")).ToListAsync();
            contas.Should().NotBeEmpty().And.OnlyContain(c => c.Descricao == "Mensalidade futura" && c.ValorOriginal == 1200m
                && c.StatusContaId != StatusConta.LiquidadaId);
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
