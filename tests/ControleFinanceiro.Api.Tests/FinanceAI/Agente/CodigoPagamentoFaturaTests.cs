using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using ControleFinanceiro.Api.Tests.Financeiro;
using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Contracts.Financeiro.Faturas;
using ControleFinanceiro.Domain.Financeiro;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ControleFinanceiro.Api.Tests.FinanceAI.Agente;

/// <summary>
/// Código de pagamento da fatura do cartão: mesma detecção/validação das contas a pagar, pelo mesmo
/// serviço na tela (API) e no MCP (gerenciar_fatura, buscar_faturas_cartao e alterar_lancamento na
/// conta da fatura). O código nunca cria despesa nem muda valor/status da fatura.
/// </summary>
public sealed class CodigoPagamentoFaturaTests(CustomWebApplicationFactory factory) : AgenteTestBase(factory)
{
    private const string Pix =
        "00020126580014br.gov.bcb.pix0136123e4567-e12b-12d1-a456-4266554400005204000053039865802BR5913Fulano de Tal6008BRASILIA62070503***63041D3D";
    private const string Boleto = "00190500954014481606906809350314337370000000100";
    private const string BoletoFormatado = "00190.50095 40144.816069 06809.350314 3 37370000000100";

    private async Task ConfigurarContaDaFaturaAsync(FinancialFixtureSeed.FixtureIds f)
    {
        await using var escopo = NovoEscopo();
        var db = escopo.ServiceProvider.GetRequiredService<IAppDbContext>();
        var cartao = await db.Cartoes.SingleAsync(c => c.Id == f.CartaoId);
        cartao.Atualizar(cartao.Nome, cartao.Bandeira, cartao.NumeroFinal, cartao.DiaFechamentoFatura, cartao.DiaVencimentoFatura,
            f.ContaBancariaId, 5000m, true,
            recebedorPadraoFaturaId: f.RecebedorId,
            formaPagamentoPadraoFaturaId: f.FormaPagamentoManualId);
        await db.SaveChangesAsync(CancellationToken.None);
    }

    private async Task<Guid> FaturaComCompraAsync(HttpClient client, FinancialFixtureSeed.FixtureIds f, int meses, decimal valor)
    {
        var data = DateOnly.FromDateTime(DateTime.UtcNow.AddMonths(meses));
        data = new DateOnly(data.Year, data.Month, 5);
        var compraId = await client.CriarCompraCartaoAsync(f, data, data, valor, $"Compra {meses}", pagadorId: null);
        (await client.GetAsync("/api/v1/faturas?pageSize=50")).EnsureSuccessStatusCode();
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

    private async Task<Estado> EstadoAsync(Guid faturaId)
    {
        await using var escopo = NovoEscopo();
        var db = escopo.ServiceProvider.GetRequiredService<IAppDbContext>();
        var fatura = await db.FaturasCartao.AsNoTracking().SingleAsync(x => x.Id == faturaId);
        var contaDaFatura = await db.ContasPagar.AsNoTracking()
            .SingleOrDefaultAsync(x => x.FaturaCartaoId == faturaId && x.CartaoId == null && x.StatusContaId != StatusConta.CanceladaId);
        return new Estado(
            fatura.Status,
            fatura.ValorTotal,
            fatura.CodigoPagamento,
            fatura.TipoCodigoPagamento,
            contaDaFatura?.ValorLiquido,
            contaDaFatura?.StatusContaId,
            contaDaFatura?.CodigoPagamento,
            await db.ContasPagar.AsNoTracking().CountAsync(x => x.FaturaCartaoId == faturaId && x.CartaoId == null),
            await db.MovimentacoesFinanceiras.AsNoTracking().CountAsync(m => m.FaturaCartaoId == faturaId),
            await db.ContasPagar.AsNoTracking().CountAsync());
    }

    private sealed record Estado(
        StatusFaturaCartao Status, decimal ValorTotal, string? CodigoPagamento, TipoCodigoPagamento? TipoCodigoPagamento,
        decimal? ContaDaFaturaValor, Guid? ContaDaFaturaStatus, string? ContaDaFaturaCodigo,
        int ContasDaFatura, int Movimentacoes, int TotalContasPagar);

    [Fact]
    public async Task Api_FecharComCodigo_EditarERemover_NaoAlteraValorStatusNemDuplicaDespesa()
    {
        var (scope, f) = await PrepararAsync();
        await using (scope)
        {
            await ConfigurarContaDaFaturaAsync(f);
            using var client = Factory.CreateClient();
            var faturaId = await FaturaComCompraAsync(client, f, 2, 250m);

            // Fatura aberta não aceita código.
            var aberta = await client.PutAsJsonAsync($"/api/v1/faturas/{faturaId}/codigo-pagamento", new { codigoPagamento = Boleto });
            aberta.IsSuccessStatusCode.Should().BeFalse();

            // Código inválido barra o fechamento inteiro.
            var invalido = await client.PostAsJsonAsync($"/api/v1/faturas/{faturaId}/fechar", new { codigoPagamento = "123" });
            invalido.StatusCode.Should().Be(HttpStatusCode.BadRequest, await invalido.Content.ReadAsStringAsync());
            (await client.GetFromJsonAsync<FaturaDetalheResponse>($"/api/v1/faturas/{faturaId}"))!.StatusCodigo.Should().Be("ABERTA");

            var fechar = await client.PostAsJsonAsync($"/api/v1/faturas/{faturaId}/fechar", new { codigoPagamento = BoletoFormatado });
            fechar.StatusCode.Should().Be(HttpStatusCode.OK, await fechar.Content.ReadAsStringAsync());
            var fechada = (await fechar.Content.ReadFromJsonAsync<FaturaDetalheResponse>())!;
            fechada.CodigoPagamento.Should().Be(Boleto);
            fechada.TipoCodigoPagamento.Should().Be("BOLETO_BANCARIO");
            fechada.ContaPagarFaturaId.Should().NotBeNull();
            var antes = await EstadoAsync(faturaId);

            var trocar = await client.PutAsJsonAsync($"/api/v1/faturas/{faturaId}/codigo-pagamento", new { codigoPagamento = Pix });
            trocar.StatusCode.Should().Be(HttpStatusCode.OK, await trocar.Content.ReadAsStringAsync());
            var trocada = (await trocar.Content.ReadFromJsonAsync<FaturaDetalheResponse>())!;
            trocada.TipoCodigoPagamento.Should().Be("PIX_COPIA_E_COLA");
            trocada.ValorTotal.Should().Be(fechada.ValorTotal);
            trocada.StatusCodigo.Should().Be(fechada.StatusCodigo);
            trocada.Itens.Should().HaveCount(fechada.Itens.Count);

            // A conta a pagar da fatura recebe o mesmo código (e aparece na listagem da tela).
            var conta = await client.GetFromJsonAsync<JsonObject>($"/api/v1/contas-pagar/{fechada.ContaPagarFaturaId}");
            conta!["pagamento"]!["codigo"]!.GetValue<string>().Should().Be(Pix);

            var lista = await client.GetFromJsonAsync<FaturaListResponse>("/api/v1/faturas?pageSize=50");
            var resumo = lista!.Items.Single(x => x.Id == faturaId);
            resumo.CodigoPagamento.Should().Be(Pix);
            resumo.ContaPagarFaturaId.Should().Be(fechada.ContaPagarFaturaId);

            var remover = await client.PutAsJsonAsync($"/api/v1/faturas/{faturaId}/codigo-pagamento", new { codigoPagamento = "" });
            remover.StatusCode.Should().Be(HttpStatusCode.OK);
            (await remover.Content.ReadFromJsonAsync<FaturaDetalheResponse>())!.CodigoPagamento.Should().BeNull();

            var depois = await EstadoAsync(faturaId);
            depois.Should().Be(antes with { CodigoPagamento = null, TipoCodigoPagamento = null, ContaDaFaturaCodigo = null });
        }
    }

    [Fact]
    public async Task Mcp_FecharComCodigo_AcaoPropria_BuscaEContaDaFatura()
    {
        var (scope, f) = await PrepararAsync();
        await using (scope)
        {
            await ConfigurarContaDaFaturaAsync(f);
            using var client = Factory.CreateClient();
            var faturaId = await FaturaComCompraAsync(client, f, 2, 180m);

            // Ação própria em fatura aberta: pendência, nada gravado.
            var aberta = await ChamarAsync(scope.ServiceProvider, "gerenciar_fatura",
                new { acao = "codigo_pagamento", faturaId, codigoPagamento = Boleto });
            Status(aberta).Should().NotBe("aguardando_confirmacao");

            var invalido = await ChamarAsync(scope.ServiceProvider, "gerenciar_fatura",
                new { acao = "fechar", faturaId, codigoPagamento = "abc" });
            Campos(invalido).Should().Contain("codigoPagamento");

            var resumo = await ChamarAsync(scope.ServiceProvider, "gerenciar_fatura",
                new { acao = "fechar", faturaId, codigoPagamento = BoletoFormatado });
            resumo["resumo"]!.GetValue<string>().Should().Contain("Código de pagamento: Boleto");
            (await EstadoAsync(faturaId)).Should().BeEquivalentTo(new { Status = StatusFaturaCartao.Aberta, CodigoPagamento = (string?)null },
                o => o.ExcludingMissingMembers());

            await using (var e = NovoEscopo())
            {
                var fechado = await ConfirmarAsync(e.ServiceProvider, "gerenciar_fatura",
                    new { acao = "fechar", faturaId, codigoPagamento = BoletoFormatado });
                fechado["resultado"]!["codigoPagamento"]!.GetValue<string>().Should().Be(Boleto);
            }

            await using (var e = NovoEscopo())
                await ConfirmarAsync(e.ServiceProvider, "gerenciar_fatura",
                    new { acao = "codigo_pagamento", faturaId, codigoPagamento = Pix });

            JsonObject busca;
            await using (var e = NovoEscopo())
            {
                var competencia = (await e.ServiceProvider.GetRequiredService<IAppDbContext>().FaturasCartao.AsNoTracking()
                    .SingleAsync(x => x.Id == faturaId)).Competencia;
                busca = await ChamarAsync(e.ServiceProvider, "buscar_faturas_cartao",
                    new { ano = int.Parse(competencia[..4]), mes = int.Parse(competencia[5..]) });
            }
            var item = busca["faturas"]!.AsArray().Single(x => x!["id"]!.GetValue<Guid>() == faturaId)!;
            item["codigoPagamento"]!.GetValue<string>().Should().Be(Pix);
            item["tipoCodigoPagamento"]!.GetValue<string>().Should().Be("PIX_COPIA_E_COLA");
            var contaDaFaturaId = item["contaPagarFaturaId"]!.GetValue<Guid>();

            // alterar_lancamento na conta da fatura: só o código, gravado na fatura pelo mesmo serviço.
            await using (var e = NovoEscopo())
            {
                var outroCampo = await ChamarAsync(e.ServiceProvider, "alterar_lancamento",
                    new { id = contaDaFaturaId, tipo = "pagar", descricao = "Outra", codigoPagamento = Boleto });
                Status(outroCampo).Should().NotBe("aguardando_confirmacao");
                Campos(outroCampo).Should().Contain("id");
            }

            await using (var e = NovoEscopo())
            {
                var alterado = await ConfirmarAsync(e.ServiceProvider, "alterar_lancamento",
                    new { id = contaDaFaturaId, tipo = "pagar", codigoPagamento = Boleto });
                alterado["resultado"]!["codigoPagamento"]!["codigo"]!.GetValue<string>().Should().Be(Boleto);
            }
            (await EstadoAsync(faturaId)).Should().BeEquivalentTo(new
            {
                Status = StatusFaturaCartao.Fechada,
                ValorTotal = 180m,
                CodigoPagamento = Boleto,
                TipoCodigoPagamento = TipoCodigoPagamento.BoletoBancario,
                ContaDaFaturaCodigo = Boleto,
                ContaDaFaturaValor = 180m,
                ContasDaFatura = 1,
                Movimentacoes = 0
            }, o => o.ExcludingMissingMembers());

            await using (var e = NovoEscopo())
                await ConfirmarAsync(e.ServiceProvider, "gerenciar_fatura", new JsonObject
                {
                    ["acao"] = "codigo_pagamento", ["faturaId"] = faturaId.ToString(), ["codigoPagamento"] = null
                });
            (await EstadoAsync(faturaId)).Should().BeEquivalentTo(new { CodigoPagamento = (string?)null, ContaDaFaturaCodigo = (string?)null },
                o => o.ExcludingMissingMembers());
        }
    }

    [Fact]
    public async Task Paridade_ApiEMcp_MesmoCodigoDeixamFaturasNoMesmoEstado()
    {
        var (scope, f) = await PrepararAsync();
        await using (scope)
        {
            await ConfigurarContaDaFaturaAsync(f);
            using var client = Factory.CreateClient();
            var faturaApi = await FaturaComCompraAsync(client, f, 2, 90m);
            var faturaMcp = await FaturaComCompraAsync(client, f, 3, 90m);
            faturaApi.Should().NotBe(faturaMcp);

            (await client.PostAsJsonAsync($"/api/v1/faturas/{faturaApi}/fechar", new { codigoPagamento = BoletoFormatado }))
                .EnsureSuccessStatusCode();
            await ConfirmarAsync(scope.ServiceProvider, "gerenciar_fatura",
                new { acao = "fechar", faturaId = faturaMcp, codigoPagamento = BoletoFormatado });
            (await EstadoAsync(faturaMcp)).Should().Be(await EstadoAsync(faturaApi) with { TotalContasPagar = (await EstadoAsync(faturaMcp)).TotalContasPagar });

            (await client.PutAsJsonAsync($"/api/v1/faturas/{faturaApi}/codigo-pagamento", new { codigoPagamento = Pix }))
                .EnsureSuccessStatusCode();
            await using (var e = NovoEscopo())
                await ConfirmarAsync(e.ServiceProvider, "gerenciar_fatura",
                    new { acao = "codigo_pagamento", faturaId = faturaMcp, codigoPagamento = Pix });
            (await EstadoAsync(faturaMcp)).Should().Be(await EstadoAsync(faturaApi) with { TotalContasPagar = (await EstadoAsync(faturaMcp)).TotalContasPagar });

            // Mesmo erro de validação nos dois canais.
            var api = await client.PutAsJsonAsync($"/api/v1/faturas/{faturaApi}/codigo-pagamento", new { codigoPagamento = "0019050095" });
            api.StatusCode.Should().Be(HttpStatusCode.BadRequest);
            await using (var e = NovoEscopo())
            {
                var mcp = await ChamarAsync(e.ServiceProvider, "gerenciar_fatura",
                    new { acao = "codigo_pagamento", faturaId = faturaMcp, codigoPagamento = "0019050095" });
                Campos(mcp).Should().Contain("codigoPagamento");
            }
            (await EstadoAsync(faturaMcp)).Should().Be(await EstadoAsync(faturaApi) with { TotalContasPagar = (await EstadoAsync(faturaMcp)).TotalContasPagar });
        }
    }
}
