using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.Financeiro.ContasPagar;
using ControleFinanceiro.Application.Financeiro.ContasReceber;
using ControleFinanceiro.Application.Financeiro.Recorrencias;
using ControleFinanceiro.Contracts.Financeiro.Faturas;
using ControleFinanceiro.Domain.Conciliacao;
using ControleFinanceiro.Domain.Financeiro;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ControleFinanceiro.Api.Tests.Financeiro;

/// <summary>
/// Fatura de cartão, recorrência e rateio: PERF-01, INT-15, INT-10, INT-11 e INT-09.
/// </summary>
public sealed class FaturaIntegridadeTests(CustomWebApplicationFactory factory)
    : IClassFixture<CustomWebApplicationFactory>
{
    private static DateOnly MesAtual => new(DatasNegocio.Hoje.Year, DatasNegocio.Hoje.Month, 1);

    // PERF-01: a fatura nasce e é totalizada na gravação da compra, sem depender de uma leitura.
    [Fact]
    public async Task CriarEditarCancelarCompra_SincronizaFaturaNaGravacao()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);

        var compraA = await CriarCompraCartaoAsync(client, fixture, "2026-04-05", 100m, "Compra A");
        await CriarCompraCartaoAsync(client, fixture, "2026-04-06", 50m, "Compra B");

        (await TotaisDasFaturasAsync()).Should().Equal(("2026-04", 150m));

        (await client.PostAsJsonAsync($"/api/v1/contas-pagar/{compraA}/cancelar", new { }))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        (await TotaisDasFaturasAsync()).Should().Equal(("2026-04", 50m));
    }

    // PERF-01: GET de lista, detalhe e itens não grava nada.
    [Fact]
    public async Task LeituraDeFatura_NaoSincronizaNemGrava()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        await CriarCompraCartaoAsync(client, fixture, "2026-04-05", 100m, "Compra");

        Guid faturaId;
        using (var scope = factory.Services.CreateWorkspaceScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
            faturaId = await db.FaturasCartao.Select(x => x.Id).SingleAsync();
            // Simula um total divergente gravado fora da aplicação: só uma escrita deve corrigi-lo.
            await db.FaturasCartao.ExecuteUpdateAsync(s => s.SetProperty(x => x.ValorTotal, 1m));
        }

        (await client.GetAsync("/api/v1/faturas")).EnsureSuccessStatusCode();
        (await client.GetAsync($"/api/v1/faturas/{faturaId}")).EnsureSuccessStatusCode();
        (await client.GetAsync($"/api/v1/faturas/{faturaId}/itens")).EnsureSuccessStatusCode();

        (await TotaisDasFaturasAsync()).Should().Equal(("2026-04", 1m));

        var lista = await client.GetFromJsonAsync<FaturaListResponse>("/api/v1/faturas");
        lista!.Items.Single().QuantidadeItens.Should().Be(1);
        var detalhe = await client.GetFromJsonAsync<FaturaDetalheResponse>($"/api/v1/faturas/{faturaId}");
        detalhe!.Itens.Should().ContainSingle();
    }

    // INT-15: criar a compra faltante pela conciliação soma ao total; não o substitui pela soma das vinculadas.
    [Fact]
    public async Task ConciliacaoCriarItem_TotalContinuaSendoASomaDeTodosOsItens_EVinculaTodosOsPagadores()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        await CriarCompraCartaoAsync(client, fixture, "2026-09-05", 3000m, "Compra grande", dataVencimento: "2026-09-20");

        Guid faturaId, sessionId, itemId;
        using (var scope = factory.Services.CreateWorkspaceScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
            faturaId = await db.FaturasCartao.Where(x => x.Competencia == "2026-09").Select(x => x.Id).SingleAsync();
            var item = ItemConciliacao.CriarFatura(new DateOnly(2026, 9, 1), "LOJA", 50m, "faltante", 1, 1);
            var session = ControleFinanceiro.Domain.Conciliacao.Conciliacao.CriarFatura("fatura.pdf", faturaId, "hash-faltante", [item], null, 3050m);
            db.Conciliacoes.Add(session);
            await db.SaveChangesAsync(CancellationToken.None);
            sessionId = session.Id;
            itemId = item.Id;
        }

        var response = await client.PostAsJsonAsync($"/api/v1/faturas/{faturaId}/conciliacoes/{sessionId}/itens/{itemId}/criar", new
        {
            descricao = "Compra faltante",
            recebedorId = fixture.RecebedorId,
            pagadorId = fixture.PagadorId,
            pagadoresAdicionaisIds = new[] { fixture.MembroId },
            formaPagamentoId = fixture.FormaPagamentoCartaoId,
            rateios = new[] { new { contaGerencialId = fixture.ContaGerencialDespesaId, valor = 50m } }
        });
        response.StatusCode.Should().Be(HttpStatusCode.NoContent, await response.Content.ReadAsStringAsync());

        (await TotaisDasFaturasAsync()).Should().Equal(("2026-09", 3050m));
        using var verificacao = factory.Services.CreateWorkspaceScope();
        var contexto = verificacao.ServiceProvider.GetRequiredService<IAppDbContext>();
        var criadas = await contexto.ContasPagar.Where(x => x.Descricao.StartsWith("Compra faltante")).ToListAsync();
        criadas.Should().HaveCount(2);
        criadas.Should().OnlyContain(x => x.FaturaCartaoId == faturaId);
    }

    // INT-15: o total impresso no PDF fica na conciliação, não sobrescreve o total da fatura.
    [Fact]
    public async Task ConciliacaoUpload_NaoSubstituiTotalDaFaturaPeloDoDocumento()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        await ConfigurarCartaoAsync(fixture, 3, 13);
        await CriarCompraCartaoAsync(client, fixture, "2026-04-01", 150m, "Mercado", dataVencimento: "2026-04-13");

        Guid faturaId;
        using (var scope = factory.Services.CreateWorkspaceScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
            faturaId = await db.FaturasCartao.Select(x => x.Id).SingleAsync();
        }

        var builder = new UglyToad.PdfPig.Writer.PdfDocumentBuilder();
        var font = builder.AddStandard14Font(UglyToad.PdfPig.Fonts.Standard14Fonts.Standard14Font.Helvetica);
        var page = builder.AddPage(UglyToad.PdfPig.Content.PageSize.A4);
        string[] lines = ["Aplicativo Bradesco Cartoes", "Data: 03/04/2026 - 07:54", "Vencimento", "13/04/2026",
            "CLIENTE EXEMPLO - VISA", "XXXX.XXXX.XXXX.1111", "05/03", "MERCADO", "150,00", "06/03", "PADARIA", "80,00"];
        for (var n = 0; n < lines.Length; n++)
            page.AddText(lines[n], 10, new UglyToad.PdfPig.Core.PdfPoint(40, 800 - n * 15), font);
        using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent(builder.Build()), "arquivo", "bradesco.pdf");
        var upload = await client.PostAsync($"/api/v1/faturas/{faturaId}/conciliacoes", form);
        upload.StatusCode.Should().Be(HttpStatusCode.OK, await upload.Content.ReadAsStringAsync());

        (await TotaisDasFaturasAsync()).Should().Equal(("2026-04", 150m));
    }

    // INT-10: remover da fatura uma conta recorrente não a apaga; a regra não recria o mês.
    [Fact]
    public async Task RemoverDaFatura_ContaRecorrente_CancelaENaoRecria()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        var origemId = await CriarCompraRecorrenteCartaoAsync(client, fixture);

        Guid regraId, futuraId;
        using (var scope = factory.Services.CreateWorkspaceScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
            regraId = (await db.ContasPagar.SingleAsync(x => x.Id == origemId)).RegraRecorrenciaId!.Value;
            (await db.ContasPagar.CountAsync()).Should().Be(7);
            var inicioFutura = MesAtual.AddMonths(2);
            futuraId = await db.ContasPagar
                .Where(x => x.DataVencimento >= inicioFutura && x.DataVencimento < inicioFutura.AddMonths(1))
                .Select(x => x.Id).SingleAsync();
        }

        (await client.DeleteAsync($"/api/v1/contas-pagar/{origemId}/remover-da-fatura"))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await client.PostAsync($"/api/v1/contas-pagar/{futuraId}/remover-da-fatura", null))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);

        using (var scope = factory.Services.CreateWorkspaceScope())
        {
            var gerador = scope.ServiceProvider.GetRequiredService<RecorrenciaAppService>();
            await gerador.GerarOcorrenciasRecorrentesNoMesAsync(MesAtual, CancellationToken.None);
        }

        using var verificacao = factory.Services.CreateWorkspaceScope();
        var contexto = verificacao.ServiceProvider.GetRequiredService<IAppDbContext>();
        var contas = await contexto.ContasPagar.OrderBy(x => x.DataVencimento).ToListAsync();
        contas.Should().HaveCount(7, "o mês removido não pode ser gerado de novo");
        contas.Where(x => x.Id == origemId || x.Id == futuraId).Should().HaveCount(2)
            .And.OnlyContain(x => x.StatusContaId == StatusConta.CanceladaId && x.RemovidaDaFatura);
        contas.Count(x => x.StatusContaId != StatusConta.CanceladaId).Should().Be(5);
        (await verificacao.ServiceProvider.GetRequiredService<RecorrenciaAppService>().ObterAsync(regraId, CancellationToken.None))
            .Should().NotBeNull("a regra continua visível para ser pausada ou encerrada");

        var faturas = await client.GetFromJsonAsync<FaturaListResponse>("/api/v1/faturas?pageSize=50");
        faturas!.Items.Should().NotContain(x => x.Competencia == MesAtual.ToString("yyyy-MM"),
            "sem itens restantes, a fatura aberta do mês removido deixa de existir");
        faturas.Items.Should().HaveCount(5).And.OnlyContain(x => x.ValorTotal == 100m && x.QuantidadeItens == 1);
    }

    // INT-11: liquidar com "atualizar valor" persiste os rateios no novo valor.
    [Fact]
    public async Task LiquidarContaPagarAtualizandoValor_PersisteRateiosProporcionais()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        var contaId = await CriarContaPagarRateadaAsync(client, fixture, 100m);

        (await client.PostAsJsonAsync($"/api/v1/contas-pagar/{contaId}/liquidar", new
        {
            dataLiquidacao = "2026-04-10",
            contaBancariaId = fixture.ContaBancariaId,
            valorLiquidacao = 120m,
            atualizarValorConta = true
        })).StatusCode.Should().Be(HttpStatusCode.OK);

        (await RateiosAsync(contaId, receber: false)).Should().BeEquivalentTo(new[]
        {
            (fixture.ContaGerencialDespesaId, 72m),
            (fixture.ContaGerencialAdministrativaId, 48m)
        });
    }

    // INT-11: cancelar o restante de uma conta parcial ajusta os rateios ao valor pago.
    [Fact]
    public async Task CancelarContaPagarParcial_PersisteRateiosDoValorPago()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        var contaId = await CriarContaPagarRateadaAsync(client, fixture, 100m);

        (await client.PostAsJsonAsync($"/api/v1/contas-pagar/{contaId}/liquidar", new
        {
            dataLiquidacao = "2026-04-10",
            contaBancariaId = fixture.ContaBancariaId,
            valorLiquidacao = 50m
        })).StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.PostAsJsonAsync($"/api/v1/contas-pagar/{contaId}/cancelar", new { }))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        (await RateiosAsync(contaId, receber: false)).Should().BeEquivalentTo(new[]
        {
            (fixture.ContaGerencialDespesaId, 30m),
            (fixture.ContaGerencialAdministrativaId, 20m)
        });
    }

    // INT-11: idem para Contas a Receber, cancelando o valor restante na própria liquidação.
    [Fact]
    public async Task LiquidarContaReceberCancelandoRestante_PersisteRateiosDoValorRecebido()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        var outraReceita = await client.PostAsJsonAsync("/api/v1/contas-gerenciais", new
        {
            codigo = "REC2", descricao = "Receita de Produtos", tipo = "Receita", contaPaiId = (string?)null, ativo = true
        });
        outraReceita.EnsureSuccessStatusCode();
        var outraReceitaId = (await outraReceita.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var response = await client.PostAsJsonAsync("/api/v1/contas-receber", new
        {
            dataEmissao = "2026-04-05",
            pagadorId = fixture.PagadorId,
            dataVencimento = "2026-04-10",
            formaPagamentoId = fixture.FormaPagamentoManualId,
            valorOriginal = 200m,
            quantidadeParcelas = 1,
            descricao = "Projeto rateado",
            rateios = new[]
            {
                new { contaGerencialId = fixture.ContaGerencialReceitaId, valor = 150m },
                new { contaGerencialId = outraReceitaId, valor = 50m }
            }
        });
        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        var contaId = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        (await client.PostAsJsonAsync($"/api/v1/contas-receber/{contaId}/liquidar", new
        {
            dataLiquidacao = "2026-04-10",
            contaBancariaId = fixture.ContaBancariaId,
            valorLiquidacao = 100m,
            cancelarValorRestante = true
        })).StatusCode.Should().Be(HttpStatusCode.OK);

        (await RateiosAsync(contaId, receber: true)).Should().BeEquivalentTo(new[]
        {
            (fixture.ContaGerencialReceitaId, 75m),
            (outraReceitaId, 25m)
        });
    }

    // INT-09: gerações simultâneas da mesma regra não duplicam meses.
    [Fact]
    public async Task GeracaoConcorrenteDaMesmaRegra_NaoDuplicaOcorrencias()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        var inicio = MesAtual.AddDays(14);
        var pagar = await client.PostAsJsonAsync("/api/v1/contas-pagar", new
        {
            dataEmissao = inicio, recebedorId = fixture.RecebedorId, dataVencimento = inicio,
            formaPagamentoId = fixture.FormaPagamentoManualId, valorOriginal = 80m, quantidadeParcelas = 1,
            descricao = "Aluguel",
            rateios = new[] { new { contaGerencialId = fixture.ContaGerencialDespesaId, valor = 80m } },
            recorrencia = new { tipoPeriodicidade = "Mensal", tipoDia = "DiaFixo", diaOrdemMensal = 15,
                dataInicio = inicio, permiteEdicaoOcorrenciaIndividual = true }
        });
        pagar.StatusCode.Should().Be(HttpStatusCode.Created, await pagar.Content.ReadAsStringAsync());
        var receber = await client.PostAsJsonAsync("/api/v1/contas-receber", new
        {
            dataEmissao = inicio, pagadorId = fixture.PagadorId, dataVencimento = inicio,
            formaPagamentoId = fixture.FormaPagamentoManualId, valorOriginal = 90m, quantidadeParcelas = 1,
            descricao = "Mensalidade",
            rateios = new[] { new { contaGerencialId = fixture.ContaGerencialReceitaId, valor = 90m } },
            recorrencia = new { tipoPeriodicidade = "Mensal", tipoDia = "DiaFixo", diaOrdemMensal = 15,
                dataInicio = inicio, permiteEdicaoOcorrenciaIndividual = true }
        });
        receber.StatusCode.Should().Be(HttpStatusCode.Created, await receber.Content.ReadAsStringAsync());

        using (var scope = factory.Services.CreateWorkspaceScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
            await db.ContasPagar.Where(x => x.Origem == OrigemLancamento.Recorrencia).ExecuteDeleteAsync();
            await db.ContasReceber.Where(x => x.Origem == OrigemLancamento.Recorrencia).ExecuteDeleteAsync();
        }

        var ateData = MesAtual.AddMonths(4).AddDays(27);
        var escopos = Enumerable.Range(0, 6).Select(_ => factory.Services.CreateWorkspaceScope()).ToArray();
        try
        {
            var geracoes = new List<Func<Task>>();
            foreach (var escopo in escopos)
            {
                var db = escopo.ServiceProvider.GetRequiredService<IAppDbContext>();
                var regras = await db.RegrasRecorrencia.ToListAsync();
                var regraPagar = regras.Single(x => x.TipoLancamento == TipoLancamentoRecorrencia.ContaPagar);
                var regraReceber = regras.Single(x => x.TipoLancamento == TipoLancamentoRecorrencia.ContaReceber);
                var servicoPagar = escopo.ServiceProvider.GetRequiredService<IContaPagarRecorrenciaService>();
                var servicoReceber = escopo.ServiceProvider.GetRequiredService<IContaReceberRecorrenciaService>();
                geracoes.Add(async () =>
                {
                    await servicoPagar.GerarPorRegraAsync(regraPagar, ateData, CancellationToken.None);
                    await servicoReceber.GerarPorRegraAsync(regraReceber, ateData, CancellationToken.None);
                });
            }

            await Task.WhenAll(geracoes.Select(g => Task.Run(g)));
        }
        finally
        {
            foreach (var escopo in escopos) escopo.Dispose();
        }

        using var verificacao = factory.Services.CreateWorkspaceScope();
        var contexto = verificacao.ServiceProvider.GetRequiredService<IAppDbContext>();
        var mesesPagar = await contexto.ContasPagar.Select(x => x.DataVencimento).ToListAsync();
        var mesesReceber = await contexto.ContasReceber.Select(x => x.DataVencimento).ToListAsync();
        mesesPagar.Should().HaveCount(5).And.OnlyHaveUniqueItems();
        mesesReceber.Should().HaveCount(5).And.OnlyHaveUniqueItems();
    }

    private async Task<List<(string Competencia, decimal ValorTotal)>> TotaisDasFaturasAsync()
    {
        using var scope = factory.Services.CreateWorkspaceScope();
        var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
        var faturas = await db.FaturasCartao.AsNoTracking().OrderBy(x => x.Competencia)
            .Select(x => new { x.Competencia, x.ValorTotal }).ToListAsync();
        return faturas.Select(x => (x.Competencia, x.ValorTotal)).ToList();
    }

    private async Task<List<(Guid ContaGerencialId, decimal Valor)>> RateiosAsync(Guid contaId, bool receber)
    {
        using var scope = factory.Services.CreateWorkspaceScope();
        var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
        var rateios = await db.RateiosContaGerencial.AsNoTracking()
            .Where(x => receber ? x.ContaReceberId == contaId : x.ContaPagarId == contaId)
            .Select(x => new { x.ContaGerencialId, x.Valor }).ToListAsync();
        return rateios.Select(x => (x.ContaGerencialId, x.Valor)).ToList();
    }

    private async Task ConfigurarCartaoAsync(FinancialFixtureSeed.FixtureIds fixture, int fechamento, int vencimento)
    {
        using var scope = factory.Services.CreateWorkspaceScope();
        var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
        var cartao = await db.Cartoes.SingleAsync(c => c.Id == fixture.CartaoId);
        cartao.Atualizar(cartao.Nome, cartao.Bandeira, cartao.NumeroFinal, fechamento, vencimento,
            fixture.ContaBancariaId, 5000m, true);
        await db.SaveChangesAsync(CancellationToken.None);
    }

    private static async Task<Guid> CriarContaPagarRateadaAsync(HttpClient client, FinancialFixtureSeed.FixtureIds fixture, decimal valor)
    {
        var response = await client.PostAsJsonAsync("/api/v1/contas-pagar", new
        {
            dataEmissao = "2026-04-05",
            recebedorId = fixture.RecebedorId,
            dataVencimento = "2026-04-10",
            formaPagamentoId = fixture.FormaPagamentoManualId,
            valorOriginal = valor,
            quantidadeParcelas = 1,
            descricao = "Conta rateada",
            rateios = new[]
            {
                new { contaGerencialId = fixture.ContaGerencialDespesaId, valor = valor * 0.6m },
                new { contaGerencialId = fixture.ContaGerencialAdministrativaId, valor = valor * 0.4m }
            }
        });
        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private static async Task<Guid> CriarCompraCartaoAsync(
        HttpClient client, FinancialFixtureSeed.FixtureIds fixture, string dataEmissao, decimal valor, string descricao,
        string dataVencimento = "2026-04-20")
    {
        var response = await client.PostAsJsonAsync("/api/v1/contas-pagar", new
        {
            dataEmissao,
            pagadorId = fixture.MembroId,
            recebedorId = fixture.RecebedorId,
            dataVencimento,
            formaPagamentoId = fixture.FormaPagamentoCartaoId,
            cartaoId = fixture.CartaoId,
            valorOriginal = valor,
            quantidadeParcelas = 1,
            descricao,
            rateios = new[] { new { contaGerencialId = fixture.ContaGerencialDespesaId, valor } }
        });
        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private static async Task<Guid> CriarCompraRecorrenteCartaoAsync(HttpClient client, FinancialFixtureSeed.FixtureIds fixture)
    {
        var data = MesAtual.AddDays(4);
        var response = await client.PostAsJsonAsync("/api/v1/contas-pagar", new
        {
            dataEmissao = data, dataCompra = data, dataVencimento = data,
            recebedorId = fixture.RecebedorId, formaPagamentoId = fixture.FormaPagamentoCartaoId,
            cartaoId = fixture.CartaoId, valorOriginal = 100m, quantidadeParcelas = 1, descricao = "Assinatura cartão",
            rateios = new[] { new { contaGerencialId = fixture.ContaGerencialDespesaId, valor = 100m } },
            recorrencia = new
            {
                tipoPeriodicidade = "Mensal", tipoDia = "DiaFixo", diaOrdemMensal = 5,
                dataInicio = data, permiteEdicaoOcorrenciaIndividual = true
            }
        });
        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }


    // INT-38: valores por pagador precisam fechar o valor do item.
    [Fact]
    public async Task ConciliacaoCriarItem_ValoresPorPagadorQueNaoFecham_Retorna400ESemContas()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        await CriarCompraCartaoAsync(client, fixture, "2026-09-05", 3000m, "Compra grande", dataVencimento: "2026-09-20");

        Guid faturaId, sessionId, itemId;
        using (var scope = factory.Services.CreateWorkspaceScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
            faturaId = await db.FaturasCartao.Where(x => x.Competencia == "2026-09").Select(x => x.Id).SingleAsync();
            var item = ItemConciliacao.CriarFatura(new DateOnly(2026, 9, 1), "LOJA", 100m, "faltante-valores", 1, 1);
            var session = ControleFinanceiro.Domain.Conciliacao.Conciliacao.CriarFatura("fatura.pdf", faturaId, "hash-valores", [item], null, 3100m);
            db.Conciliacoes.Add(session);
            await db.SaveChangesAsync(CancellationToken.None);
            sessionId = session.Id;
            itemId = item.Id;
        }

        var response = await client.PostAsJsonAsync($"/api/v1/faturas/{faturaId}/conciliacoes/{sessionId}/itens/{itemId}/criar", new
        {
            descricao = "Compra dividida",
            recebedorId = fixture.RecebedorId,
            pagadorId = fixture.PagadorId,
            pagadoresAdicionaisIds = new[] { fixture.MembroId },
            valoresPorPagador = new[] { 10m, 10m },
            formaPagamentoId = fixture.FormaPagamentoCartaoId,
            rateios = new[] { new { contaGerencialId = fixture.ContaGerencialDespesaId, valor = 100m } }
        });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, await response.Content.ReadAsStringAsync());
        using var verificacao = factory.Services.CreateWorkspaceScope();
        var contexto = verificacao.ServiceProvider.GetRequiredService<IAppDbContext>();
        (await contexto.ContasPagar.CountAsync(x => x.Descricao.StartsWith("Compra dividida"))).Should().Be(0);
    }
}
