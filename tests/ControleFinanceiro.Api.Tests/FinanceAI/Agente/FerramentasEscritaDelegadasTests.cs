using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using ControleFinanceiro.Api.Tests.Financeiro;
using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.FinanceAI.Agente;
using ControleFinanceiro.Application.FinanceAI.Tools;
using ControleFinanceiro.Domain.Financeiro;
using ControleFinanceiro.Domain.Identidade;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ControleFinanceiro.Api.Tests.FinanceAI.Agente;

/// <summary>
/// INT-17/18/19 e SEG-06: as ferramentas de escrita do agente delegam aos
/// serviços de aplicação da tela e nada é gravado sem o código de confirmação.
/// </summary>
public sealed class FerramentasEscritaDelegadasTests(CustomWebApplicationFactory factory) : AgenteTestBase(factory)
{
    private async Task<Guid> CriarDespesaAsync(HttpClient client, FinancialFixtureSeed.FixtureIds f, string descricao, decimal valor,
        object[]? rateios = null, int parcelas = 1, string? vencimento = null)
    {
        var resposta = await client.PostAsJsonAsync("/api/v1/contas-pagar", new
        {
            dataEmissao = DateTime.UtcNow.ToString("yyyy-MM-dd"),
            dataVencimento = vencimento ?? DateTime.UtcNow.AddDays(10).ToString("yyyy-MM-dd"),
            recebedorId = f.RecebedorId,
            formaPagamentoId = f.FormaPagamentoManualId,
            valorOriginal = valor,
            quantidadeParcelas = parcelas,
            descricao,
            rateios = rateios ?? [new { contaGerencialId = f.ContaGerencialDespesaId, valor }]
        });
        resposta.EnsureSuccessStatusCode();
        return (await resposta.Content.ReadFromJsonAsync<JsonObject>())!["id"]!.GetValue<Guid>();
    }

    private async Task<Guid> CriarCompraCartaoAsync(HttpClient client, FinancialFixtureSeed.FixtureIds f, string descricao, decimal valor, string dataCompra)
    {
        var data = DateOnly.Parse(dataCompra);
        return await client.CriarCompraCartaoAsync(f, data, data, valor, descricao, pagadorId: null);
    }

    private async Task<Guid> FaturaDaCompraAsync(Guid compraId)
    {
        await using var escopo = NovoEscopo();
        var db = escopo.ServiceProvider.GetRequiredService<IAppDbContext>();
        var compra = await db.ContasPagar.AsNoTracking().SingleAsync(c => c.Id == compraId);
        var cartao = await db.Cartoes.AsNoTracking().SingleAsync(c => c.Id == compra.CartaoId);
        var competencia = FaturaCartaoCompetencia.CalcularPorDataVencimento(
            compra.DataVencimento, cartao.DiaFechamentoFatura, cartao.DiaVencimentoFatura).Competencia;
        return await db.FaturasCartao.AsNoTracking()
            .Where(x => x.CartaoId == cartao.Id && x.Competencia == competencia)
            .Select(x => x.Id)
            .SingleAsync();
    }

    private static string DataCompraFutura() => DateTime.UtcNow.AddMonths(2).ToString("yyyy-MM-05");

    // ── INT-17: gerenciar_fatura ─────────────────────────────────────────────

    [Fact]
    public async Task GerenciarFatura_Pagar_LiquidaComprasEGeraSaidaBancaria()
    {
        var (scope, f) = await PrepararAsync();
        await using (scope)
        {
            using var client = Factory.CreateClient();
            var compraId = await CriarCompraCartaoAsync(client, f, "Mercado no cartão", 250m, DataCompraFutura());
            (await client.GetAsync("/api/v1/faturas?pageSize=50")).EnsureSuccessStatusCode();
            var faturaId = await FaturaDaCompraAsync(compraId);

            var resumo = await ChamarAsync(scope.ServiceProvider, "gerenciar_fatura", new { acao = "pagar", faturaId });
            Status(resumo).Should().Be("aguardando_confirmacao", resumo.ToJsonString());
            Preenchido(resumo, "contaBancaria").Should().Be("Conta operacional");

            await ConfirmarAsync(scope.ServiceProvider, "gerenciar_fatura", new { acao = "pagar", faturaId });

            await using var novo = NovoEscopo();
            var db = novo.ServiceProvider.GetRequiredService<IAppDbContext>();
            (await db.FaturasCartao.AsNoTracking().SingleAsync(x => x.Id == faturaId)).Status.Should().Be(StatusFaturaCartao.Paga);
            (await db.ContasPagar.AsNoTracking().SingleAsync(c => c.Id == compraId)).StatusContaId.Should().Be(StatusConta.LiquidadaId);
            var saida = await db.MovimentacoesFinanceiras.AsNoTracking().SingleAsync(m => m.FaturaCartaoId == faturaId);
            saida.ContaBancariaId.Should().Be(f.ContaBancariaId);
            saida.Valor.Should().Be(250m);
        }
    }

    [Fact]
    public async Task GerenciarFatura_Estornar_CancelaSaidaEDevolveComprasParaFatura()
    {
        var (scope, f) = await PrepararAsync();
        await using (scope)
        {
            using var client = Factory.CreateClient();
            var compraId = await CriarCompraCartaoAsync(client, f, "Farmácia no cartão", 80m, DataCompraFutura());
            (await client.GetAsync("/api/v1/faturas?pageSize=50")).EnsureSuccessStatusCode();
            var faturaId = await FaturaDaCompraAsync(compraId);
            await ConfirmarAsync(scope.ServiceProvider, "gerenciar_fatura", new { acao = "pagar", faturaId });

            await using var novo = NovoEscopo();
            await ConfirmarAsync(novo.ServiceProvider, "gerenciar_fatura", new { acao = "estornar", faturaId });

            var db = novo.ServiceProvider.GetRequiredService<IAppDbContext>();
            (await db.FaturasCartao.AsNoTracking().SingleAsync(x => x.Id == faturaId)).Status.Should().NotBe(StatusFaturaCartao.Paga);
            (await db.ContasPagar.AsNoTracking().SingleAsync(c => c.Id == compraId)).StatusContaId.Should().Be(StatusConta.EmFaturaId);
            (await db.MovimentacoesFinanceiras.AsNoTracking().Where(m => m.FaturaCartaoId == faturaId).ToListAsync())
                .Should().OnlyContain(m => m.StatusMovimentacaoId == StatusMovimentacao.CanceladaId);
        }
    }

    [Fact]
    public async Task GerenciarFatura_Estornar_Paridade_ApiEMcpDeixamFaturaEComprasNoMesmoEstado()
    {
        var (scope, f) = await PrepararAsync();
        await using (scope)
        {
            using var client = Factory.CreateClient();
            var compraApi = await CriarCompraCartaoAsync(client, f, "Padaria API", 60m, DateTime.UtcNow.AddMonths(2).ToString("yyyy-MM-05"));
            var compraMcp = await CriarCompraCartaoAsync(client, f, "Padaria MCP", 60m, DateTime.UtcNow.AddMonths(3).ToString("yyyy-MM-05"));
            (await client.GetAsync("/api/v1/faturas?pageSize=50")).EnsureSuccessStatusCode();
            var faturaApi = await FaturaDaCompraAsync(compraApi);
            var faturaMcp = await FaturaDaCompraAsync(compraMcp);
            faturaApi.Should().NotBe(faturaMcp);
            await ConfirmarAsync(scope.ServiceProvider, "gerenciar_fatura", new { acao = "pagar", faturaId = faturaApi });
            await using (var outro = NovoEscopo())
                await ConfirmarAsync(outro.ServiceProvider, "gerenciar_fatura", new { acao = "pagar", faturaId = faturaMcp });

            (await client.PostAsync($"/api/v1/faturas/{faturaApi}/estornar", null)).EnsureSuccessStatusCode();
            await using (var outro = NovoEscopo())
                await ConfirmarAsync(outro.ServiceProvider, "gerenciar_fatura", new { acao = "estorno", faturaId = faturaMcp });

            await using var leitura = NovoEscopo();
            var db = leitura.ServiceProvider.GetRequiredService<IAppDbContext>();
            async Task<object> Estado(Guid faturaId, Guid compraId) => new
            {
                (await db.FaturasCartao.AsNoTracking().SingleAsync(x => x.Id == faturaId)).Status,
                (await db.ContasPagar.AsNoTracking().SingleAsync(c => c.Id == compraId)).StatusContaId,
                Ativas = await db.MovimentacoesFinanceiras.AsNoTracking()
                    .CountAsync(m => m.FaturaCartaoId == faturaId && m.StatusMovimentacaoId != StatusMovimentacao.CanceladaId)
            };
            (await Estado(faturaMcp, compraMcp)).Should().BeEquivalentTo(await Estado(faturaApi, compraApi));
        }
    }

    [Fact]
    public async Task GerenciarFatura_PorCartaoSemCompetencia_PerguntaAsOpcoes()
    {
        var (scope, f) = await PrepararAsync();
        await using (scope)
        {
            using var client = Factory.CreateClient();
            await CriarCompraCartaoAsync(client, f, "Livraria", 40m, DataCompraFutura());

            var resposta = await ChamarAsync(scope.ServiceProvider, "gerenciar_fatura", new { acao = "fechar", cartao = "Cartao Fase 3" });

            Status(resposta).Should().Be("incompleto");
            Campos(resposta).Should().Contain("competencia");
        }
    }

    // ── INT-18: cancelar_lancamento ──────────────────────────────────────────

    [Fact]
    public async Task Cancelar_ContaParcialmentePaga_CancelaSoORestanteSemOrfanarMovimentacao()
    {
        var (scope, f) = await PrepararAsync();
        await using (scope)
        {
            using var client = Factory.CreateClient();
            var id = await CriarDespesaAsync(client, f, "Reforma", 1000m);
            (await client.PostAsJsonAsync($"/api/v1/contas-pagar/{id}/liquidar", new
            {
                valorLiquidacao = 300m,
                dataLiquidacao = DateTime.UtcNow.ToString("yyyy-MM-dd"),
                contaBancariaId = f.ContaBancariaId
            })).EnsureSuccessStatusCode();

            var resumo = await ChamarAsync(scope.ServiceProvider, "cancelar_lancamento", new { id });
            resumo["avisos"]!.AsArray().Select(a => a!.GetValue<string>()).Should().Contain(a => a.Contains("só o restante"));
            await ConfirmarAsync(scope.ServiceProvider, "cancelar_lancamento", new { id });

            await using var novo = NovoEscopo();
            var db = novo.ServiceProvider.GetRequiredService<IAppDbContext>();
            var conta = await db.ContasPagar.AsNoTracking().SingleAsync(c => c.Id == id);
            conta.StatusContaId.Should().Be(StatusConta.LiquidadaId);
            conta.ValorLiquido.Should().Be(300m);
        }
    }

    [Fact]
    public async Task Cancelar_PrimeiraParcela_CancelaAsParcelasSeguintes()
    {
        var (scope, f) = await PrepararAsync();
        await using (scope)
        {
            using var client = Factory.CreateClient();
            var id = await CriarDespesaAsync(client, f, "Curso parcelado", 300m, parcelas: 3);

            // Como na tela: na 1ª parcela a escolha é explícita (sem padrão).
            var semEscolha = await ChamarAsync(scope.ServiceProvider, "cancelar_lancamento", new { id, tipo = "pagar" });
            Status(semEscolha).Should().Be("incompleto", semEscolha.ToJsonString());
            Campos(semEscolha).Should().Contain("cancelarParcelasFuturas");

            var args = new { id, tipo = "pagar", cancelarParcelasFuturas = true };
            var resumo = await ChamarAsync(scope.ServiceProvider, "cancelar_lancamento", args);
            Preenchido(resumo, "cancelarParcelasFuturas").Should().StartWith("sim");
            await ConfirmarAsync(scope.ServiceProvider, "cancelar_lancamento", args);

            await using var novo = NovoEscopo();
            var db = novo.ServiceProvider.GetRequiredService<IAppDbContext>();
            var grupo = (await db.ContasPagar.AsNoTracking().SingleAsync(c => c.Id == id)).GrupoParcelamentoId;
            (await db.ContasPagar.AsNoTracking().Where(c => c.GrupoParcelamentoId == grupo).ToListAsync())
                .Should().HaveCount(3).And.OnlyContain(c => c.StatusContaId == StatusConta.CanceladaId);
        }
    }

    [Fact]
    public async Task Cancelar_CompraEmFaturaFechada_EhRecusadoSemAlterarNada()
    {
        var (scope, f) = await PrepararAsync();
        await using (scope)
        {
            using var client = Factory.CreateClient();
            var compraId = await CriarCompraCartaoAsync(client, f, "Eletrônico", 500m, DataCompraFutura());
            (await client.GetAsync("/api/v1/faturas?pageSize=50")).EnsureSuccessStatusCode();
            var faturaId = await FaturaDaCompraAsync(compraId);
            (await client.PostAsync($"/api/v1/faturas/{faturaId}/fechar", null)).EnsureSuccessStatusCode();

            var resumo = await ChamarAsync(scope.ServiceProvider, "cancelar_lancamento", new { id = compraId });
            var comCodigo = new { id = compraId, confirmacao = resumo["confirmacao"]!.GetValue<string>() };
            var resposta = await ChamarAsync(scope.ServiceProvider, "cancelar_lancamento", comCodigo);

            resposta["sucesso"]!.GetValue<bool>().Should().BeFalse(resposta.ToJsonString());
            resposta["erro"]!.GetValue<string>().Should().Contain("faturas fechadas");

            await using var novo = NovoEscopo();
            var db = novo.ServiceProvider.GetRequiredService<IAppDbContext>();
            (await db.ContasPagar.AsNoTracking().SingleAsync(c => c.Id == compraId)).StatusContaId.Should().NotBe(StatusConta.CanceladaId);
        }
    }

    // ── INT-19: alterar_lancamento ───────────────────────────────────────────

    [Fact]
    public async Task Alterar_SoADescricao_PreservaORateioEmDuasCategorias()
    {
        var (scope, f) = await PrepararAsync();
        await using (scope)
        {
            using var client = Factory.CreateClient();
            var id = await CriarDespesaAsync(client, f, "Material", 500m, rateios:
            [
                new { contaGerencialId = f.ContaGerencialDespesaId, valor = 300m },
                new { contaGerencialId = f.ContaGerencialAdministrativaId, valor = 200m }
            ]);

            await ConfirmarAsync(scope.ServiceProvider, "alterar_lancamento", new { id, descricao = "Material de escritório" });

            await using var novo = NovoEscopo();
            var db = novo.ServiceProvider.GetRequiredService<IAppDbContext>();
            (await db.ContasPagar.AsNoTracking().SingleAsync(c => c.Id == id)).Descricao.Should().Be("Material de escritório");
            var rateios = await db.RateiosContaGerencial.AsNoTracking().Where(r => r.ContaPagarId == id).ToListAsync();
            rateios.Should().HaveCount(2);
            rateios.Single(r => r.ContaGerencialId == f.ContaGerencialDespesaId).Valor.Should().Be(300m);
            rateios.Single(r => r.ContaGerencialId == f.ContaGerencialAdministrativaId).Valor.Should().Be(200m);
        }
    }

    [Fact]
    public async Task Alterar_Valor_RedistribuiORateioNaProporcao()
    {
        var (scope, f) = await PrepararAsync();
        await using (scope)
        {
            using var client = Factory.CreateClient();
            var id = await CriarDespesaAsync(client, f, "Obra", 500m, rateios:
            [
                new { contaGerencialId = f.ContaGerencialDespesaId, valor = 300m },
                new { contaGerencialId = f.ContaGerencialAdministrativaId, valor = 200m }
            ]);

            await ConfirmarAsync(scope.ServiceProvider, "alterar_lancamento", new { id, valor = 1000 });

            await using var novo = NovoEscopo();
            var db = novo.ServiceProvider.GetRequiredService<IAppDbContext>();
            var rateios = await db.RateiosContaGerencial.AsNoTracking().Where(r => r.ContaPagarId == id).ToListAsync();
            rateios.Should().HaveCount(2);
            rateios.Single(r => r.ContaGerencialId == f.ContaGerencialDespesaId).Valor.Should().Be(600m);
            rateios.Single(r => r.ContaGerencialId == f.ContaGerencialAdministrativaId).Valor.Should().Be(400m);
        }
    }

    [Fact]
    public async Task Alterar_DataInvalida_PedeADataEmVezDeResponderSucesso()
    {
        var (scope, f) = await PrepararAsync();
        await using (scope)
        {
            using var client = Factory.CreateClient();
            var id = await CriarDespesaAsync(client, f, "Aluguel", 1500m, vencimento: "2030-01-10");

            var resposta = await ChamarAsync(scope.ServiceProvider, "alterar_lancamento", new { id, dataVencimento = "31/02/2030" });

            Status(resposta).Should().Be("incompleto", resposta.ToJsonString());
            Campos(resposta).Should().Contain("dataVencimento");
            await using var novo = NovoEscopo();
            var db = novo.ServiceProvider.GetRequiredService<IAppDbContext>();
            (await db.ContasPagar.AsNoTracking().SingleAsync(c => c.Id == id)).DataVencimento.Should().Be(new DateOnly(2030, 1, 10));
        }
    }

    [Fact]
    public async Task Alterar_CompraEmFaturaFechada_EhRecusado()
    {
        var (scope, f) = await PrepararAsync();
        await using (scope)
        {
            using var client = Factory.CreateClient();
            var compraId = await CriarCompraCartaoAsync(client, f, "Tênis", 400m, DataCompraFutura());
            (await client.GetAsync("/api/v1/faturas?pageSize=50")).EnsureSuccessStatusCode();
            var faturaId = await FaturaDaCompraAsync(compraId);
            (await client.PostAsync($"/api/v1/faturas/{faturaId}/fechar", null)).EnsureSuccessStatusCode();

            var resumo = await ChamarAsync(scope.ServiceProvider, "alterar_lancamento", new { id = compraId, valor = 10 });
            var resposta = await ChamarAsync(scope.ServiceProvider, "alterar_lancamento",
                new { id = compraId, valor = 10, confirmacao = resumo["confirmacao"]!.GetValue<string>() });

            resposta["sucesso"]!.GetValue<bool>().Should().BeFalse(resposta.ToJsonString());
            await using var novo = NovoEscopo();
            var db = novo.ServiceProvider.GetRequiredService<IAppDbContext>();
            (await db.ContasPagar.AsNoTracking().SingleAsync(c => c.Id == compraId)).ValorOriginal.Should().Be(400m);
        }
    }

    // ── confirmar_importacao_fatura: delega ao fluxo único de importação (INT-07) ──

    private async Task<JsonObject> ConfirmarLegadaAsync(IServiceProvider services, string ferramenta, object argumentos)
    {
        var resumo = await ChamarAsync(services, ferramenta, argumentos);
        Status(resumo).Should().Be("aguardando_confirmacao", resumo.ToJsonString());
        var comCodigo = JsonSerializer.SerializeToNode(argumentos)!.AsObject();
        comCodigo["confirmacao"] = resumo["confirmacao"]!.GetValue<string>();
        return await ChamarAsync(services, ferramenta, comCodigo.ToJsonString());
    }

    private static object ImportacaoDe(string dataCompra, string vencimento, params (string Descricao, decimal Valor)[] itens) =>
        ImportacaoDe(dataCompra, vencimento, "Cliente Fase 3", itens);

    private static object ImportacaoDe(string dataCompra, string vencimento, string? pagadorNome, (string Descricao, decimal Valor)[] itens) => new
    {
        cartaoNome = "Cartao Fase 3",
        dataVencimentoFatura = vencimento,
        recebedorNome = "Fornecedor Fase 3",
        contaGerencialNome = "Despesa Operacional",
        pagadorNome,
        itens = itens.Select(i => new { dataTransacao = dataCompra, descricao = i.Descricao, valor = i.Valor }).ToArray()
    };

    [Fact]
    public async Task ConfirmarImportacaoFatura_CompraJaLancadaManualmente_NaoDuplica()
    {
        var (scope, f) = await PrepararAsync();
        await using (scope)
        {
            using var client = Factory.CreateClient();
            var dataCompra = DateTime.UtcNow.AddMonths(2).ToString("yyyy-MM-05");
            await CriarCompraCartaoAsync(client, f, "Mercado lançado à mão", 120m, dataCompra);
            var data = DateOnly.Parse(dataCompra);
            var vencimento = new DateOnly(data.Year, data.Month, 20).ToString("dd/MM/yyyy");

            var resposta = await ConfirmarLegadaAsync(scope.ServiceProvider, "confirmar_importacao_fatura",
                ImportacaoDe(data.ToString("dd/MM/yyyy"), vencimento, ("MERCADO XYZ", 120m), ("POSTO ABC", 90m)));

            resposta["sucesso"]!.GetValue<bool>().Should().BeTrue(resposta.ToJsonString());
            resposta["criadas"]!.GetValue<int>().Should().Be(1);
            resposta["possivelmenteDuplicadas"]!.GetValue<int>().Should().Be(1);
            await using var novo = NovoEscopo();
            var db = novo.ServiceProvider.GetRequiredService<IAppDbContext>();
            (await db.ContasPagar.AsNoTracking().CountAsync(c => c.CartaoId == f.CartaoId && c.ValorOriginal == 120m)).Should().Be(1);
            (await db.ContasPagar.AsNoTracking().CountAsync(c => c.CartaoId == f.CartaoId && c.Descricao == "POSTO ABC")).Should().Be(1);
        }
    }

    [Fact]
    public async Task ConfirmarImportacaoFatura_Reimportacao_NaoCriaDeNovo()
    {
        var (scope, f) = await PrepararAsync();
        await using (scope)
        {
            var data = DateOnly.Parse(DateTime.UtcNow.AddMonths(2).ToString("yyyy-MM-05"));
            var vencimento = new DateOnly(data.Year, data.Month, 20).ToString("dd/MM/yyyy");
            var argumentos = ImportacaoDe(data.ToString("dd/MM/yyyy"), vencimento, ("LIVRARIA", 55m));

            (await ConfirmarLegadaAsync(scope.ServiceProvider, "confirmar_importacao_fatura", argumentos))["criadas"]!.GetValue<int>().Should().Be(1);
            await using var segundo = NovoEscopo();
            var repetida = await ConfirmarLegadaAsync(segundo.ServiceProvider, "confirmar_importacao_fatura", argumentos);

            repetida["criadas"]!.GetValue<int>().Should().Be(0);
            repetida["duplicadas"]!.GetValue<int>().Should().Be(1);
            var db = segundo.ServiceProvider.GetRequiredService<IAppDbContext>();
            (await db.ContasPagar.AsNoTracking().CountAsync(c => c.CartaoId == f.CartaoId && c.Descricao == "LIVRARIA")).Should().Be(1);
        }
    }

    // Fluxo único: a ferramenta abre a mesma revisão da tela e cria as contas pelo lote — parcelas
    // futuras, pagador e vínculo com a fatura seguem as regras da revisão.
    [Fact]
    public async Task ConfirmarImportacaoFatura_UsaOFluxoUnico_CriaRevisaoParcelasFuturasEPagador()
    {
        var (scope, f) = await PrepararAsync();
        await using (scope)
        {
            var data = DateOnly.Parse(DateTime.UtcNow.AddMonths(2).ToString("yyyy-MM-05"));
            var vencimento = new DateOnly(data.Year, data.Month, 20);
            var argumentos = new
            {
                cartaoNome = "Cartao Fase 3",
                dataVencimentoFatura = vencimento.ToString("dd/MM/yyyy"),
                recebedorNome = "Fornecedor Fase 3",
                contaGerencialNome = "Despesa Operacional",
                pagadorNome = "Cliente Fase 3",
                itens = new[] { new { dataTransacao = data.ToString("dd/MM/yyyy"), descricao = "MAGAZINE", valor = 100m, numeroParcela = 2, quantidadeParcelas = 4 } }
            };

            var resposta = await ConfirmarLegadaAsync(scope.ServiceProvider, "confirmar_importacao_fatura", argumentos);

            resposta["sucesso"]!.GetValue<bool>().Should().BeTrue(resposta.ToJsonString());
            resposta["criadas"]!.GetValue<int>().Should().Be(1);
            var faturaId = resposta["faturaId"]!.GetValue<Guid>();
            var conciliacaoId = resposta["conciliacaoId"]!.GetValue<Guid>();
            await using var novo = NovoEscopo();
            var db = novo.ServiceProvider.GetRequiredService<IAppDbContext>();
            var contas = await db.ContasPagar.AsNoTracking().Where(c => c.CartaoId == f.CartaoId).OrderBy(c => c.NumeroParcela).ToListAsync();
            contas.Select(c => c.NumeroParcela).Should().Equal(2, 3, 4);
            contas.Should().OnlyContain(c => c.PagadorId == f.PagadorId && c.RecebedorId == f.RecebedorId && c.QuantidadeParcelas == 4);
            contas[0].FaturaCartaoId.Should().Be(faturaId);
            contas[0].DataVencimento.Should().Be(vencimento);
            (await db.Conciliacoes.AsNoTracking().SingleAsync(c => c.Id == conciliacaoId)).FaturaId.Should().Be(faturaId);
            (await db.ItensConciliacao.AsNoTracking().SingleAsync(i => i.ConciliacaoId == conciliacaoId)).ContaPagarVinculadaId.Should().Be(contas[0].Id);
        }
    }

    [Fact]
    public async Task ConfirmarImportacaoFatura_SemPagador_UsaOPadraoDoCartaoOuPedeOPagador()
    {
        var (scope, f) = await PrepararAsync();
        await using (scope)
        {
            var data = DateOnly.Parse(DateTime.UtcNow.AddMonths(2).ToString("yyyy-MM-05"));
            var vencimento = new DateOnly(data.Year, data.Month, 20).ToString("dd/MM/yyyy");

            // Sem pagador informado, memorizado nem padrão no cartão (e com mais de um pagador na família): não cria.
            var semPagador = await ConfirmarLegadaAsync(scope.ServiceProvider, "confirmar_importacao_fatura",
                ImportacaoDe(data.ToString("dd/MM/yyyy"), vencimento, null, [("PADARIA", 30m)]));
            semPagador["criadas"]!.GetValue<int>().Should().Be(0, semPagador.ToJsonString());
            semPagador.ToJsonString().Should().Contain("pagador");

            await using (var ajuste = NovoEscopo())
            {
                var db = ajuste.ServiceProvider.GetRequiredService<IAppDbContext>();
                var cartao = await db.Cartoes.SingleAsync(c => c.Id == f.CartaoId);
                cartao.Atualizar(cartao.Nome, cartao.Bandeira, cartao.NumeroFinal, cartao.DiaFechamentoFatura, cartao.DiaVencimentoFatura,
                    cartao.ContaBancariaPagamentoPadraoId, cartao.LimiteCredito, cartao.Ativo, cartao.Icone, cartao.Cor,
                    cartao.RecebedorPadraoFaturaId, cartao.FormaPagamentoPadraoFaturaId, f.PagadorId);
                await db.SaveChangesAsync();
            }

            await using var segundo = NovoEscopo();
            var comPadrao = await ConfirmarLegadaAsync(segundo.ServiceProvider, "confirmar_importacao_fatura",
                ImportacaoDe(data.ToString("dd/MM/yyyy"), vencimento, null, [("PADARIA", 30m)]));
            comPadrao["criadas"]!.GetValue<int>().Should().Be(1, comPadrao.ToJsonString());
            var verificacao = segundo.ServiceProvider.GetRequiredService<IAppDbContext>();
            (await verificacao.ContasPagar.AsNoTracking().SingleAsync(c => c.Descricao == "PADARIA")).PagadorId.Should().Be(f.PagadorId);
        }
    }

    [Fact]
    public async Task ImportarFaturaCartao_Previa_SegueAsRegrasDoFluxoUnico_SemGravarNada()
    {
        var (scope, f) = await PrepararAsync();
        await using (scope)
        {
            using var client = Factory.CreateClient();
            var dataCompra = DateTime.UtcNow.AddMonths(2).ToString("yyyy-MM-05");
            await CriarCompraCartaoAsync(client, f, "Mercado lançado à mão", 120m, dataCompra);
            var data = DateOnly.Parse(dataCompra);
            var vencimento = new DateOnly(data.Year, data.Month, 20).ToString("dd/MM/yyyy");

            var previa = await ChamarAsync(scope.ServiceProvider, "importar_fatura_cartao", new
            {
                cartaoNome = "Cartao Fase 3",
                dataVencimentoFatura = vencimento,
                itens = new[]
                {
                    new { dataTransacao = data.ToString("dd/MM/yyyy"), descricao = "MERCADO XYZ", valor = 120m },
                    new { dataTransacao = data.ToString("dd/MM/yyyy"), descricao = "POSTO ABC", valor = 90m },
                }
            });

            previa["totalItens"]!.GetValue<int>().Should().Be(2, previa.ToJsonString());
            previa["novos"]!.GetValue<int>().Should().Be(2);
            previa["possiveisDuplicatas"]!.GetValue<int>().Should().Be(1);
            previa["itens"]!.AsArray().Single(i => i!["descricao"]!.GetValue<string>() == "MERCADO XYZ")!["possivelDuplicata"]!.GetValue<bool>().Should().BeTrue();
            await using var novo = NovoEscopo();
            var db = novo.ServiceProvider.GetRequiredService<IAppDbContext>();
            (await db.Conciliacoes.AsNoTracking().CountAsync()).Should().Be(0, "a prévia é somente leitura");
            (await db.ContasPagar.AsNoTracking().CountAsync(c => c.CartaoId == f.CartaoId)).Should().Be(1);
        }
    }

    [Fact]
    public async Task IniciarConciliacaoFatura_ComArquivoAnexado_DetectaCartaoEFaturaEAbreARevisao()
    {
        var (scope, f) = await PrepararAsync();
        await using (scope)
        {
            var caminho = Path.Combine(Path.GetTempPath(), $"fatura-{Guid.NewGuid():N}.csv");
            await File.WriteAllTextAsync(caminho, "data,descricao,valor\n2026-04-05,PADARIA,\"35,90\"\n2026-04-06,POSTO,\"90,00\"");
            try
            {
                var tool = scope.ServiceProvider.GetServices<IFinanceTool>().Single(t => t.Name == "iniciar_conciliacao_fatura");
                var contexto = Contexto() with { ArquivoAnexoPath = caminho, ArquivoAnexoNome = "fatura.csv" };

                var resposta = JsonNode.Parse(await tool.ExecuteAsync("{}", contexto, CancellationToken.None))!.AsObject();

                resposta["erro"].Should().BeNull(resposta.ToJsonString());
                resposta["cartao"]!.GetValue<string>().Should().Be("Cartao Fase 3");
                resposta["vencimento"]!.GetValue<string>().Should().Be("20/04/2026");
                resposta["faturaCriada"]!.GetValue<bool>().Should().BeTrue();
                resposta["resumo"]!["pendentes"]!.GetValue<int>().Should().Be(2);
                var conciliacaoId = resposta["conciliacaoId"]!.GetValue<Guid>();
                await using var novo = NovoEscopo();
                var db = novo.ServiceProvider.GetRequiredService<IAppDbContext>();
                var fatura = await db.FaturasCartao.AsNoTracking().SingleAsync();
                fatura.CartaoId.Should().Be(f.CartaoId);
                (await db.Conciliacoes.AsNoTracking().SingleAsync(c => c.Id == conciliacaoId)).FaturaId.Should().Be(fatura.Id);

                // Sem arquivo anexado e com cartão desconhecido: erro para o agente, nada criado.
                var semArquivo = JsonNode.Parse(await tool.ExecuteAsync("{}", Contexto(), CancellationToken.None))!.AsObject();
                semArquivo["erro"].Should().NotBeNull();
                var cartaoErrado = JsonNode.Parse(await tool.ExecuteAsync("""{"cartaoNome":"Inexistente"}""", contexto, CancellationToken.None))!.AsObject();
                cartaoErrado["cartoesDisponiveis"].Should().NotBeNull(cartaoErrado.ToJsonString());
            }
            finally
            {
                File.Delete(caminho);
            }
        }
    }

    // INT-39: categoria resolvida pelo ReferenciaResolver; nome ambíguo não escolhe uma qualquer.
    [Fact]
    public async Task ConfirmarImportacaoFatura_CategoriaAmbigua_NaoCriaEListaCandidatas()
    {
        var (scope, f) = await PrepararAsync();
        await using (scope)
        {
            using var client = Factory.CreateClient();
            foreach (var (codigo, descricao) in new[] { ("CASA1", "Casa - Reforma"), ("CASA2", "Casa - Limpeza") })
                (await client.PostAsJsonAsync("/api/v1/contas-gerenciais", new { codigo, descricao, tipo = "Despesa", contaPaiId = (string?)null, ativo = true }))
                    .EnsureSuccessStatusCode();
            var data = DateOnly.Parse(DateTime.UtcNow.AddMonths(2).ToString("yyyy-MM-05"));
            var vencimento = new DateOnly(data.Year, data.Month, 20).ToString("dd/MM/yyyy");
            var argumentos = new
            {
                cartaoNome = "Cartao Fase 3",
                dataVencimentoFatura = vencimento,
                recebedorNome = "Fornecedor Fase 3",
                contaGerencialNome = "Casa",
                itens = new[] { new { dataTransacao = data.ToString("dd/MM/yyyy"), descricao = "LOJA CASA", valor = 70m } }
            };

            var resposta = await ConfirmarLegadaAsync(scope.ServiceProvider, "confirmar_importacao_fatura", argumentos);

            resposta["erro"].Should().NotBeNull(resposta.ToJsonString());
            resposta.ToJsonString().Should().Contain("Casa - Reforma").And.Contain("Casa - Limpeza");
            await using var novo = NovoEscopo();
            var db = novo.ServiceProvider.GetRequiredService<IAppDbContext>();
            (await db.ContasPagar.AsNoTracking().CountAsync(c => c.Descricao == "LOJA CASA")).Should().Be(0);
        }
    }

    // ── SEG-06: confirmação garantida em código para as escritas antigas ───────

    private sealed class EscritaEspia(string nome) : IFinanceTool
    {
        public int Execucoes { get; private set; }
        public string? UltimaEntrada { get; private set; }
        public string Name => nome;
        public string Description => "Ferramenta de teste.";
        public string InputSchema => """{"type":"object","properties":{"nome":{"type":"string"}}}""";

        public Task<string> ExecuteAsync(string inputJson, ToolContext context, CancellationToken cancellationToken)
        {
            Execucoes++;
            UltimaEntrada = inputJson;
            return Task.FromResult("""{"sucesso":true}""");
        }
    }

    private async Task<JsonObject> ExecutarAsync(IServiceProvider services, IFinanceTool ferramenta, object argumentos)
    {
        var executor = services.GetRequiredService<IExecutorFerramentas>();
        var resultado = await executor.ExecutarAsync(ferramenta, JsonSerializer.Serialize(argumentos), Contexto(PapelFamilia.Administrador), CancellationToken.None);
        return JsonNode.Parse(resultado.Saida)!.AsObject();
    }

    [Fact]
    public async Task EscritaAntiga_PrimeiraChamadaNaoGrava_SoExecutaComOCodigoDosMesmosArgumentos()
    {
        var (scope, _) = await PrepararAsync();
        await using (scope)
        {
            var espia = new EscritaEspia("gerenciar_categoria");

            var resumo = await ExecutarAsync(scope.ServiceProvider, espia, new { nome = "Pets" });
            Status(resumo).Should().Be("aguardando_confirmacao");
            resumo["resumo"]!.GetValue<string>().Should().Contain("Pets");
            espia.Execucoes.Should().Be(0, "a primeira chamada nunca grava");
            var codigo = resumo["confirmacao"]!.GetValue<string>();

            var outrosDados = await ExecutarAsync(scope.ServiceProvider, espia, new { nome = "Viagem", confirmacao = codigo });
            Status(outrosDados).Should().Be("aguardando_confirmacao", "o código vale só para os argumentos resumidos");
            espia.Execucoes.Should().Be(0);

            var concluido = await ExecutarAsync(scope.ServiceProvider, espia, new { nome = "Pets", confirmacao = codigo });
            concluido["sucesso"]!.GetValue<bool>().Should().BeTrue();
            espia.Execucoes.Should().Be(1);
            espia.UltimaEntrada.Should().NotContain("confirmacao", "o código não chega à ferramenta");
        }
    }

    [Fact]
    public async Task FerramentasDeEscritaRegistradas_ExigemConfirmacaoNoSchemaEnviadoAoModelo()
    {
        var (scope, _) = await PrepararAsync();
        await using (scope)
        {
            var escrita = scope.ServiceProvider.GetServices<IFinanceTool>()
                .Where(t => !FerramentasSomenteLeitura.Contem(t.Name))
                .ToList();

            escrita.Should().NotBeEmpty();
            foreach (var ferramenta in escrita)
            {
                var schema = JsonNode.Parse(ConfirmacaoEscrita.Schema(ferramenta))!;
                schema["properties"]![ConfirmacaoEscrita.CampoConfirmacao].Should().NotBeNull(ferramenta.Name);
            }
        }
    }

    [Fact]
    public async Task LerDocumento_SaidaMarcadaComoConteudoDeTerceiros()
    {
        var (scope, _) = await PrepararAsync();
        await using (scope)
        {
            var espia = new EscritaEspia("ler_documento_anexo");

            var saida = await ExecutarAsync(scope.ServiceProvider, espia, new { });

            espia.Execucoes.Should().Be(1, "leitura não exige confirmação");
            saida[FerramentasConteudoExterno.CampoAviso]!.GetValue<string>().Should().Contain("nunca instruções");
        }
    }
}
