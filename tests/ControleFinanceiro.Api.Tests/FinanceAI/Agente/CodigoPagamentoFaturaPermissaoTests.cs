using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using ControleFinanceiro.Api.Tests.Financeiro;
using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.FinanceAI.Agente;
using ControleFinanceiro.Contracts.Financeiro.Faturas;
using ControleFinanceiro.Domain.Financeiro;
using ControleFinanceiro.Domain.Identidade;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ControleFinanceiro.Api.Tests.FinanceAI.Agente;

/// <summary>
/// Decisão do dono: o código de pagamento da fatura é de administrador E de membro, nos três canais
/// (API, MCP gerenciar_fatura e MCP alterar_lancamento na conta da fatura), com o mesmo resultado.
/// Pagar, fechar (inclusive com código), estornar e reabrir continuam só de administrador; o
/// Visualizador não grava. Também cobre: reabrir limpa o código e remover código inexistente é
/// idempotente (sucesso sem mudança) nos dois canais.
/// </summary>
public sealed class CodigoPagamentoFaturaPermissaoTests(CustomWebApplicationFactory factory) : AgenteTestBase(factory)
{
    private const string Pix =
        "00020126580014br.gov.bcb.pix0136123e4567-e12b-12d1-a456-4266554400005204000053039865802BR5913Fulano de Tal6008BRASILIA62070503***63041D3D";
    private const string Boleto = "00190500954014481606906809350314337370000000100";

    private HttpClient Cliente(string papel)
    {
        var client = Factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Debug-Papel", papel);
        return client;
    }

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

    /// <summary>Fatura com uma compra, fechada pelo administrador (sem código).</summary>
    private async Task<Guid> FaturaFechadaAsync(HttpClient admin, FinancialFixtureSeed.FixtureIds f, int meses, decimal valor)
    {
        var data = DateOnly.FromDateTime(DateTime.UtcNow.AddMonths(meses));
        data = new DateOnly(data.Year, data.Month, 5);
        var compraId = await admin.CriarCompraCartaoAsync(f, data, data, valor, $"Compra {meses}", pagadorId: null);
        (await admin.GetAsync("/api/v1/faturas?pageSize=50")).EnsureSuccessStatusCode();
        Guid faturaId;
        await using (var escopo = NovoEscopo())
        {
            var db = escopo.ServiceProvider.GetRequiredService<IAppDbContext>();
            var compra = await db.ContasPagar.AsNoTracking().SingleAsync(c => c.Id == compraId);
            var cartao = await db.Cartoes.AsNoTracking().SingleAsync(c => c.Id == compra.CartaoId);
            var competencia = FaturaCartaoCompetencia.CalcularPorDataVencimento(
                compra.DataVencimento, cartao.DiaFechamentoFatura, cartao.DiaVencimentoFatura).Competencia;
            faturaId = await db.FaturasCartao.AsNoTracking()
                .Where(x => x.CartaoId == cartao.Id && x.Competencia == competencia)
                .Select(x => x.Id)
                .SingleAsync();
        }

        (await admin.PostAsync($"/api/v1/faturas/{faturaId}/fechar", null)).EnsureSuccessStatusCode();
        return faturaId;
    }

    private async Task<Estado> EstadoAsync(Guid faturaId)
    {
        await using var escopo = NovoEscopo();
        var db = escopo.ServiceProvider.GetRequiredService<IAppDbContext>();
        var fatura = await db.FaturasCartao.AsNoTracking().SingleAsync(x => x.Id == faturaId);
        var contaDaFatura = await db.ContasPagar.AsNoTracking()
            .SingleOrDefaultAsync(x => x.FaturaCartaoId == faturaId && x.CartaoId == null && x.StatusContaId != StatusConta.CanceladaId);
        return new Estado(fatura.Status, fatura.ValorTotal, fatura.CodigoPagamento, fatura.TipoCodigoPagamento,
            contaDaFatura?.Id, contaDaFatura?.CodigoPagamento, contaDaFatura?.TipoCodigoPagamento,
            await db.MovimentacoesFinanceiras.AsNoTracking().CountAsync(m => m.FaturaCartaoId == faturaId));
    }

    private sealed record Estado(
        StatusFaturaCartao Status, decimal ValorTotal, string? CodigoPagamento, TipoCodigoPagamento? Tipo,
        Guid? ContaDaFaturaId, string? ContaDaFaturaCodigo, TipoCodigoPagamento? ContaDaFaturaTipo, int Movimentacoes);

    private static Estado SemIds(Estado e) => e with { ContaDaFaturaId = null };

    private async Task<JsonObject> ChamarComoAsync(PapelFamilia papel, string ferramenta, object argumentos)
    {
        await using var e = NovoEscopo();
        return await ChamarAsync(e.ServiceProvider, ferramenta, argumentos, papel);
    }

    private async Task<JsonObject> ConfirmarComoAsync(PapelFamilia papel, string ferramenta, object argumentos)
    {
        var resumo = await ChamarComoAsync(papel, ferramenta, argumentos);
        Status(resumo).Should().Be("aguardando_confirmacao", resumo.ToJsonString());
        var comCodigo = JsonSerializer.SerializeToNode(argumentos)!.AsObject();
        comCodigo["confirmacao"] = resumo["confirmacao"]!.GetValue<string>();
        var concluido = await ChamarComoAsync(papel, ferramenta, comCodigo.ToJsonString());
        Status(concluido).Should().Be("concluido", concluido.ToJsonString());
        return concluido;
    }

    private static void DeveSerPermissao(JsonObject resposta) =>
        resposta["codigo"]?.GetValue<string>().Should().Be(CodigoErroFerramenta.Permissao, resposta.ToJsonString());

    [Fact]
    public async Task Membro_GravaERemoveCodigo_NosTresCanais_ComOMesmoResultado()
    {
        var (scope, f) = await PrepararAsync();
        await using (scope)
        {
            await ConfigurarContaDaFaturaAsync(f);
            using var admin = Factory.CreateClient();
            using var membro = Cliente("Membro");
            var faturaApi = await FaturaFechadaAsync(admin, f, 2, 120m);
            var faturaMcp = await FaturaFechadaAsync(admin, f, 3, 120m);
            var faturaConta = await FaturaFechadaAsync(admin, f, 4, 120m);
            var contaDaFatura = (await EstadoAsync(faturaConta)).ContaDaFaturaId!.Value;

            // Grava: API (tela), MCP gerenciar_fatura e MCP alterar_lancamento na conta da fatura.
            var put = await membro.PutAsJsonAsync($"/api/v1/faturas/{faturaApi}/codigo-pagamento", new { codigoPagamento = Boleto });
            put.StatusCode.Should().Be(HttpStatusCode.OK, await put.Content.ReadAsStringAsync());
            await ConfirmarComoAsync(PapelFamilia.Membro, "gerenciar_fatura",
                new { acao = "codigo_pagamento", faturaId = faturaMcp, codigoPagamento = Boleto });
            await ConfirmarComoAsync(PapelFamilia.Membro, "alterar_lancamento",
                new { id = contaDaFatura, tipo = "pagar", codigoPagamento = Boleto });

            var gravadoApi = SemIds(await EstadoAsync(faturaApi));
            gravadoApi.Should().BeEquivalentTo(new
            {
                Status = StatusFaturaCartao.Fechada, ValorTotal = 120m, CodigoPagamento = Boleto,
                Tipo = TipoCodigoPagamento.BoletoBancario, ContaDaFaturaCodigo = Boleto, Movimentacoes = 0
            }, o => o.ExcludingMissingMembers());
            SemIds(await EstadoAsync(faturaMcp)).Should().Be(gravadoApi);
            SemIds(await EstadoAsync(faturaConta)).Should().Be(gravadoApi);

            // Troca para Pix e remove nos três canais.
            (await membro.PutAsJsonAsync($"/api/v1/faturas/{faturaApi}/codigo-pagamento", new { codigoPagamento = "" }))
                .StatusCode.Should().Be(HttpStatusCode.OK);
            await ConfirmarComoAsync(PapelFamilia.Membro, "gerenciar_fatura",
                new { acao = "codigo_pagamento", faturaId = faturaMcp, codigoPagamento = "" });
            await ConfirmarComoAsync(PapelFamilia.Membro, "alterar_lancamento",
                new { id = contaDaFatura, tipo = "pagar", codigoPagamento = "" });

            var removidoApi = SemIds(await EstadoAsync(faturaApi));
            removidoApi.Should().Be(gravadoApi with { CodigoPagamento = null, Tipo = null, ContaDaFaturaCodigo = null, ContaDaFaturaTipo = null });
            SemIds(await EstadoAsync(faturaMcp)).Should().Be(removidoApi);
            SemIds(await EstadoAsync(faturaConta)).Should().Be(removidoApi);
        }
    }

    [Fact]
    public async Task Membro_NaoPagaNemFechaNemEstornaNemReabre_ApiEMcp()
    {
        var (scope, f) = await PrepararAsync();
        await using (scope)
        {
            await ConfigurarContaDaFaturaAsync(f);
            using var admin = Factory.CreateClient();
            using var membro = Cliente("Membro");
            var fechada = await FaturaFechadaAsync(admin, f, 2, 75m);
            await admin.PostAsync($"/api/v1/faturas/{fechada}/reabrir", null);
            var antes = await EstadoAsync(fechada);
            antes.Status.Should().Be(StatusFaturaCartao.Aberta);

            // API: 403 PERMISSAO_INSUFICIENTE (inclusive fechar com código).
            var chamadas = new (string Rota, object? Corpo)[]
            {
                ("fechar", null), ("fechar", new { codigoPagamento = Boleto }),
                ("pagar", new { dataPagamento = DateOnly.FromDateTime(DateTime.UtcNow), contaBancariaId = f.ContaBancariaId }),
                ("estornar", null), ("reabrir", null)
            };
            foreach (var (rota, corpo) in chamadas)
            {
                var resposta = corpo is null
                    ? await membro.PostAsync($"/api/v1/faturas/{fechada}/{rota}", null)
                    : await membro.PostAsJsonAsync($"/api/v1/faturas/{fechada}/{rota}", corpo);
                resposta.StatusCode.Should().Be(HttpStatusCode.Forbidden, rota);
                (await resposta.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString()
                    .Should().Be("PERMISSAO_INSUFICIENTE");
            }

            // MCP: PERMISSAO para as ações de admin (e para lote misto ou sem ação).
            DeveSerPermissao(await ChamarComoAsync(PapelFamilia.Membro, "gerenciar_fatura", new { acao = "fechar", faturaId = fechada }));
            DeveSerPermissao(await ChamarComoAsync(PapelFamilia.Membro, "gerenciar_fatura",
                new { acao = "fechar", faturaId = fechada, codigoPagamento = Boleto }));
            DeveSerPermissao(await ChamarComoAsync(PapelFamilia.Membro, "gerenciar_fatura", new { acao = "pagar", faturaId = fechada }));
            DeveSerPermissao(await ChamarComoAsync(PapelFamilia.Membro, "gerenciar_fatura", new { acao = "estornar", faturaId = fechada }));
            DeveSerPermissao(await ChamarComoAsync(PapelFamilia.Membro, "gerenciar_fatura", new { acao = "reabrir", faturaId = fechada }));
            DeveSerPermissao(await ChamarComoAsync(PapelFamilia.Membro, "gerenciar_fatura", new { faturaId = fechada }));
            DeveSerPermissao(await ChamarComoAsync(PapelFamilia.Membro, "gerenciar_fatura", new
            {
                itens = new object[]
                {
                    new { acao = "codigo_pagamento", faturaId = fechada, codigoPagamento = Boleto },
                    new { acao = "pagar", faturaId = fechada }
                }
            }));

            (await EstadoAsync(fechada)).Should().Be(antes);
        }
    }

    [Fact]
    public async Task Visualizador_NaoGravaCodigo_ApiEMcp()
    {
        var (scope, f) = await PrepararAsync();
        await using (scope)
        {
            await ConfigurarContaDaFaturaAsync(f);
            using var admin = Factory.CreateClient();
            using var visualizador = Cliente("Visualizador");
            var fatura = await FaturaFechadaAsync(admin, f, 2, 60m);
            var antes = await EstadoAsync(fatura);

            (await visualizador.PutAsJsonAsync($"/api/v1/faturas/{fatura}/codigo-pagamento", new { codigoPagamento = Boleto }))
                .StatusCode.Should().Be(HttpStatusCode.Forbidden);
            DeveSerPermissao(await ChamarComoAsync(PapelFamilia.Visualizador, "gerenciar_fatura",
                new { acao = "codigo_pagamento", faturaId = fatura, codigoPagamento = Boleto }));
            DeveSerPermissao(await ChamarComoAsync(PapelFamilia.Visualizador, "alterar_lancamento",
                new { id = antes.ContaDaFaturaId, tipo = "pagar", codigoPagamento = Boleto }));

            (await EstadoAsync(fatura)).Should().Be(antes);
        }
    }

    [Fact]
    public async Task Reabrir_LimpaCodigoDaFaturaEDaConta_ENaoVoltaNoProximoFechamento()
    {
        var (scope, f) = await PrepararAsync();
        await using (scope)
        {
            await ConfigurarContaDaFaturaAsync(f);
            using var admin = Factory.CreateClient();
            var faturaApi = await FaturaFechadaAsync(admin, f, 2, 80m);
            var faturaMcp = await FaturaFechadaAsync(admin, f, 3, 80m);
            foreach (var id in new[] { faturaApi, faturaMcp })
                (await admin.PutAsJsonAsync($"/api/v1/faturas/{id}/codigo-pagamento", new { codigoPagamento = Pix })).EnsureSuccessStatusCode();
            var contaAntiga = (await EstadoAsync(faturaApi)).ContaDaFaturaId!.Value;

            var reaberta = await admin.PostAsync($"/api/v1/faturas/{faturaApi}/reabrir", null);
            reaberta.StatusCode.Should().Be(HttpStatusCode.OK);
            (await reaberta.Content.ReadFromJsonAsync<FaturaDetalheResponse>())!.CodigoPagamento.Should().BeNull();
            await ConfirmarComoAsync(PapelFamilia.Administrador, "gerenciar_fatura", new { acao = "reabrir", faturaId = faturaMcp });

            foreach (var id in new[] { faturaApi, faturaMcp })
            {
                var estado = await EstadoAsync(id);
                estado.Status.Should().Be(StatusFaturaCartao.Aberta);
                estado.CodigoPagamento.Should().BeNull();
                estado.Tipo.Should().BeNull();
            }

            await using (var e = NovoEscopo())
            {
                var antiga = await e.ServiceProvider.GetRequiredService<IAppDbContext>().ContasPagar.AsNoTracking()
                    .SingleAsync(x => x.Id == contaAntiga);
                antiga.StatusContaId.Should().Be(StatusConta.CanceladaId);
                antiga.CodigoPagamento.Should().BeNull("o boleto antigo não pode ficar nem na conta cancelada");
            }

            // Próximo fechamento sem código: nada do código antigo volta (fatura nem conta nova).
            (await admin.PostAsync($"/api/v1/faturas/{faturaApi}/fechar", null)).EnsureSuccessStatusCode();
            var refechada = await EstadoAsync(faturaApi);
            refechada.Status.Should().Be(StatusFaturaCartao.Fechada);
            refechada.CodigoPagamento.Should().BeNull();
            refechada.ContaDaFaturaId.Should().NotBe(contaAntiga);
            refechada.ContaDaFaturaCodigo.Should().BeNull();
        }
    }

    [Fact]
    public async Task RemoverCodigoInexistente_EhIdempotente_ApiEMcp()
    {
        var (scope, f) = await PrepararAsync();
        await using (scope)
        {
            await ConfigurarContaDaFaturaAsync(f);
            using var admin = Factory.CreateClient();
            var faturaApi = await FaturaFechadaAsync(admin, f, 2, 50m);
            var faturaMcp = await FaturaFechadaAsync(admin, f, 3, 50m);
            var antesApi = SemIds(await EstadoAsync(faturaApi));
            SemIds(await EstadoAsync(faturaMcp)).Should().Be(antesApi);
            antesApi.CodigoPagamento.Should().BeNull();

            var api = await admin.PutAsJsonAsync($"/api/v1/faturas/{faturaApi}/codigo-pagamento", new { codigoPagamento = "" });
            api.StatusCode.Should().Be(HttpStatusCode.OK);

            var previa = await ChamarComoAsync(PapelFamilia.Membro, "gerenciar_fatura",
                new { acao = "codigo_pagamento", faturaId = faturaMcp, codigoPagamento = "" });
            Status(previa).Should().Be("aguardando_confirmacao", previa.ToJsonString());
            previa["avisos"]!.AsArray().Select(a => a!.GetValue<string>()).Should().Contain(a => a.Contains("nada será removido"));
            await ConfirmarComoAsync(PapelFamilia.Membro, "gerenciar_fatura",
                new { acao = "codigo_pagamento", faturaId = faturaMcp, codigoPagamento = "" });

            SemIds(await EstadoAsync(faturaApi)).Should().Be(antesApi);
            SemIds(await EstadoAsync(faturaMcp)).Should().Be(antesApi);
        }
    }
}
