using System.Net;
using System.Net.Http.Json;
using ControleFinanceiro.Api.Tests.FinanceAI.Agente;
using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.Financeiro.Status;
using ControleFinanceiro.Domain.Financeiro;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ControleFinanceiro.Api.Tests.Financeiro;

/// <summary>
/// Reembolso parcelado igual à compra segue a recorrência (mês atual Pendente, seguintes Futuro,
/// promovidas pelo TransicaoStatusFuturoService) e nasce com o membro responsável: herdado da
/// origem ou informado (REST e MCP).
/// </summary>
public sealed class ReembolsoParceladoFuturoRecebedorTests(CustomWebApplicationFactory factory) : AgenteTestBase(factory)
{
    private sealed record IdPayload(Guid Id);

    private static DateOnly MesAtualDia(int dia) => new(DatasNegocio.Hoje.Year, DatasNegocio.Hoje.Month, dia);

    private static async Task<Guid> CriarDespesaParceladaAsync(HttpClient client, FinancialFixtureSeed.FixtureIds f, int parcelas, decimal valor)
    {
        var resp = await client.PostAsJsonAsync("/api/v1/contas-pagar", new
        {
            dataEmissao = DatasNegocio.Hoje.ToString("yyyy-MM-dd"),
            pagadorId = f.MembroId,
            recebedorId = f.RecebedorId,
            dataVencimento = MesAtualDia(20).ToString("yyyy-MM-dd"),
            formaPagamentoId = f.FormaPagamentoManualId,
            valorOriginal = valor,
            quantidadeParcelas = parcelas,
            descricao = "Impressora",
            rateios = new[] { new { contaGerencialId = f.ContaGerencialDespesaId, valor } }
        });
        resp.StatusCode.Should().Be(HttpStatusCode.Created, await resp.Content.ReadAsStringAsync());
        return (await resp.Content.ReadFromJsonAsync<IdPayload>())!.Id;
    }

    private static async Task<Guid> CriarReceitaParceladaAsync(HttpClient client, FinancialFixtureSeed.FixtureIds f, int parcelas, decimal valor)
    {
        var resp = await client.PostAsJsonAsync("/api/v1/contas-receber", new
        {
            dataEmissao = DatasNegocio.Hoje.ToString("yyyy-MM-dd"),
            recebedorId = f.MembroId,
            pagadorId = f.PagadorId,
            dataVencimento = MesAtualDia(20).ToString("yyyy-MM-dd"),
            formaPagamentoId = f.FormaPagamentoManualId,
            valorOriginal = valor,
            quantidadeParcelas = parcelas,
            descricao = "Venda parcelada",
            rateios = new[] { new { contaGerencialId = f.ContaGerencialReceitaId, valor } }
        });
        resp.StatusCode.Should().Be(HttpStatusCode.Created, await resp.Content.ReadAsStringAsync());
        return (await resp.Content.ReadFromJsonAsync<IdPayload>())!.Id;
    }

    private async Task<List<ContaReceber>> ContasReceberDoGrupoAsync()
    {
        await using var scope = NovoEscopo();
        var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
        return await db.ContasReceber.AsNoTracking().Where(c => c.ContaVinculadaId != null)
            .OrderBy(c => c.NumeroParcela).ToListAsync();
    }

    [Fact]
    public async Task ReembolsoParcelarIgual_MesAtualPendente_SeguintesFuturo_PromoveQuandoOMesChega()
    {
        var (scope, f) = await PrepararAsync();
        await using (scope)
        {
            using var client = Factory.CreateClient();
            var origem = await CriarDespesaParceladaAsync(client, f, 3, 300m);

            var resp = await client.PostAsJsonAsync("/api/v1/reembolsos/contas-pagar", new
            {
                contaOrigemId = origem, parcelarIgual = true, valorTotal = 300m,
                pagadoresIds = new[] { f.PagadorId }, formaPagamentoId = f.FormaPagamentoManualId,
                descricao = "Reembolso impressora",
                rateios = new[] { new { contaGerencialId = f.ContaGerencialReceitaId, valor = 300m } }
            });
            resp.StatusCode.Should().Be(HttpStatusCode.Created, await resp.Content.ReadAsStringAsync());

            var contas = await ContasReceberDoGrupoAsync();
            contas.Select(c => c.StatusContaId).Should().Equal(StatusConta.PendenteId, StatusConta.FuturoId, StatusConta.FuturoId);
            contas.Should().OnlyContain(c => c.RecebedorId == f.MembroId, "herda o pagador/responsável da origem");

            // Mês seguinte chega: a parcela 2 vira Pendente, a 3 continua Futuro.
            await using (var job = NovoEscopo())
                await job.ServiceProvider.GetRequiredService<TransicaoStatusFuturoService>()
                    .TransicionarFuturoParaPendenteAsync(default, MesAtualDia(1).AddMonths(1));

            contas = await ContasReceberDoGrupoAsync();
            contas.Select(c => c.StatusContaId).Should().Equal(StatusConta.PendenteId, StatusConta.PendenteId, StatusConta.FuturoId);
        }
    }

    [Fact]
    public async Task ReembolsoParcelaUnica_VencendoMesQueVem_ContinuaPendente_ComRecebedorInformado()
    {
        var (scope, f) = await PrepararAsync();
        await using (scope)
        {
            using var client = Factory.CreateClient();
            var origem = await CriarDespesaParceladaAsync(client, f, 1, 100m);

            var resp = await client.PostAsJsonAsync("/api/v1/reembolsos/contas-pagar", new
            {
                contaOrigemId = origem, parcelarIgual = false, valorTotal = 100m,
                pagadoresIds = new[] { f.RecebedorId }, formaPagamentoId = f.FormaPagamentoManualId,
                dataVencimento = MesAtualDia(10).AddMonths(1).ToString("yyyy-MM-dd"),
                descricao = "Reembolso", recebedorId = f.PagadorId,
                rateios = new[] { new { contaGerencialId = f.ContaGerencialReceitaId, valor = 100m } }
            });
            resp.StatusCode.Should().Be(HttpStatusCode.Created, await resp.Content.ReadAsStringAsync());

            var conta = (await ContasReceberDoGrupoAsync()).Single();
            conta.StatusContaId.Should().Be(StatusConta.PendenteId);
            conta.RecebedorId.Should().Be(f.PagadorId, "o recebedor informado prevalece sobre o herdado");
        }
    }

    [Fact]
    public async Task ReembolsoContaReceber_ParcelarIgual_FuturoEPagadorHerdadoOuInformado()
    {
        var (scope, f) = await PrepararAsync();
        await using (scope)
        {
            using var client = Factory.CreateClient();
            var receita = await CriarReceitaParceladaAsync(client, f, 2, 200m);

            var resp = await client.PostAsJsonAsync("/api/v1/reembolsos/contas-receber", new
            {
                contaOrigemId = receita, parcelarIgual = true, valorTotal = 200m,
                recebedoresIds = new[] { f.RecebedorId }, formaPagamentoId = f.FormaPagamentoManualId,
                descricao = "Repasse",
                rateios = new[] { new { contaGerencialId = f.ContaGerencialDespesaId, valor = 200m } }
            });
            resp.StatusCode.Should().Be(HttpStatusCode.Created, await resp.Content.ReadAsStringAsync());

            await using var leitura = NovoEscopo();
            var db = leitura.ServiceProvider.GetRequiredService<IAppDbContext>();
            var geradas = await db.ContasPagar.AsNoTracking().Where(c => c.ContaVinculadaId != null)
                .OrderBy(c => c.NumeroParcela).ToListAsync();
            geradas.Select(c => c.StatusContaId).Should().Equal(StatusConta.PendenteId, StatusConta.FuturoId);
            geradas.Should().OnlyContain(c => c.PagadorId == f.MembroId);
        }
    }

    [Fact]
    public async Task ReembolsoRecebedorInativoOuInexistente_DeveRetornar400()
    {
        var (scope, f) = await PrepararAsync();
        await using (scope)
        {
            using var client = Factory.CreateClient();
            var origem = await CriarDespesaParceladaAsync(client, f, 1, 100m);

            var resp = await client.PostAsJsonAsync("/api/v1/reembolsos/contas-pagar", new
            {
                contaOrigemId = origem, parcelarIgual = false, valorTotal = 100m,
                pagadoresIds = new[] { f.PagadorId }, formaPagamentoId = f.FormaPagamentoManualId,
                dataVencimento = MesAtualDia(10).ToString("yyyy-MM-dd"),
                descricao = "Reembolso", recebedorId = Guid.NewGuid(),
                rateios = new[] { new { contaGerencialId = f.ContaGerencialReceitaId, valor = 100m } }
            });
            resp.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        }
    }

    [Fact]
    public async Task Mcp_CriarReembolso_PreviaMostraRecebedorEStatus_ERecebedorExplicito()
    {
        var (scope, f) = await PrepararAsync();
        await using (scope)
        {
            using var client = Factory.CreateClient();
            var origem = await CriarDespesaParceladaAsync(client, f, 3, 300m);
            var argumentos = new
            {
                contaOrigemId = origem, parcelarIgual = true, valorTotal = 300m,
                pagadoresIds = new[] { f.RecebedorId }, formaPagamentoId = f.FormaPagamentoManualId,
                descricao = "Reembolso impressora", recebedorId = "Cliente Fase 3",
                rateios = new[] { new { contaGerencialId = f.ContaGerencialReceitaId, valor = 300m } }
            };

            var resumo = await ChamarAsync(scope.ServiceProvider, "criar_reembolso", argumentos);
            Status(resumo).Should().Be("aguardando_confirmacao", resumo.ToJsonString());
            var previa = resumo.ToJsonString();
            previa.Should().Contain("Recebedor (quem recebe): Cliente Fase 3");
            previa.Should().Contain("2 Futuro");

            await using var novo = NovoEscopo();
            var comCodigo = System.Text.Json.JsonSerializer.SerializeToNode(argumentos)!.AsObject();
            comCodigo["confirmacao"] = resumo["confirmacao"]!.GetValue<string>();
            var concluido = await ChamarAsync(novo.ServiceProvider, "criar_reembolso", comCodigo.ToJsonString());
            concluido["sucesso"]!.GetValue<bool>().Should().BeTrue(concluido.ToJsonString());
            concluido["contasReceber"]!.AsArray().Select(c => c!["status"]!.GetValue<string>())
                .Should().Equal("Pendente", "Futuro", "Futuro");

            var contas = await ContasReceberDoGrupoAsync();
            contas.Should().HaveCount(3).And.OnlyContain(c => c.RecebedorId == f.PagadorId);
        }
    }

    [Fact]
    public async Task Mcp_CriarReembolsoContaReceber_HerdaPagadorDaOrigem()
    {
        var (scope, f) = await PrepararAsync();
        await using (scope)
        {
            using var client = Factory.CreateClient();
            var receita = await CriarReceitaParceladaAsync(client, f, 1, 100m);
            var resumo = await ChamarAsync(scope.ServiceProvider, "criar_reembolso_conta_receber", new
            {
                contaOrigemId = receita, parcelarIgual = false, valorTotal = 100m,
                recebedoresIds = new[] { f.RecebedorId }, formaPagamentoId = f.FormaPagamentoManualId,
                dataVencimento = MesAtualDia(25).ToString("yyyy-MM-dd"), descricao = "Repasse",
                rateios = new[] { new { contaGerencialId = f.ContaGerencialDespesaId, valor = 100m } }
            });
            Status(resumo).Should().Be("aguardando_confirmacao", resumo.ToJsonString());
            resumo.ToJsonString().Should().Contain("Pagador (quem paga): Membro Fase 3");
        }
    }
}
