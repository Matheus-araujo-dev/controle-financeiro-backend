using System.Net;
using System.Net.Http.Json;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.ImportacoesWhatsapp;
using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Contracts.ImportacoesWhatsapp;
using ControleFinanceiro.Domain.Financeiro;
using ControleFinanceiro.Domain.ImportacoesWhatsapp;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace ControleFinanceiro.Api.Tests.Importacoes;

/// <summary>
/// INT-14: reabrir ou completar o fechamento de uma importação não pode apagar contas já liquidadas
/// (nem as movimentações bancárias do pagamento).
/// </summary>
public sealed class ImportacoesWhatsappReaberturaTests
{
    [Fact]
    public async Task ReabrirECompletar_ComContaDaFaturaLiquidada_DevemSerBloqueadosSemApagarPagamento()
    {
        await using var factory = new CustomWebApplicationFactory(services =>
        {
            services.RemoveAll<IImportSuggestionService>();
            services.AddScoped<IImportSuggestionService>(_ =>
                new FixedTypedImportSuggestionService(
                    TipoSugestaoImportacaoWhatsapp.CompraCartao,
                    """
                    {
                      "descricao":"Mercado Central",
                      "valor":300.00,
                      "dataIdentificada":"2026-04-08",
                      "tipoMovimentacaoSugerido":"Saida",
                      "emissor":"NUBANK",
                      "cartaoFinal":"8082",
                      "portador":"Matheus"
                    }
                    """));
        });

        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();

        var contaGerencialId = await PostIdAsync(client, "/api/v1/contas-gerenciais", new
        {
            codigo = "DES.10.02", descricao = "Mercado", tipo = "Despesa", contaPaiId = (Guid?)null, ativo = true
        });
        var pagadorId = await PostIdAsync(client, "/api/v1/pessoas", new { nome = "Matheus", tipoPessoa = "Fisica" });
        var recebedorFaturaId = await PostIdAsync(client, "/api/v1/pessoas", new { nome = "Nubank", tipoPessoa = "Juridica" });
        await PostIdAsync(client, "/api/v1/formas-pagamento", new
        {
            nome = "Cartao de credito", tipo = "Credito", ehCartao = true, baixarAutomaticamente = false, ativo = true
        });
        var cartaoId = await PostIdAsync(client, "/api/v1/cartoes", new
        {
            nome = "Cartao Nubank", bandeira = "Mastercard", numeroFinal = "8082",
            diaFechamentoFatura = 5, diaVencimentoFatura = 15, ativo = true
        });
        var contaBancariaId = await PostIdAsync(client, "/api/v1/contas-bancarias", new
        {
            nome = "Conta operacional", banco = "Banco Exemplo", agencia = "0001", numeroConta = "12345-6",
            tipoConta = "Corrente", saldoInicial = 1000m, dataSaldoInicial = "2026-04-01", ativo = true
        });

        var webhook = await client.PostAsJsonAsync("/api/v1/importacoes-whatsapp/webhook", new
        {
            tipoOrigem = "Texto", remetente = "5511900011111", textoBruto = "Compra no mercado"
        });
        webhook.EnsureSuccessStatusCode();
        var detalhe = (await webhook.Content.ReadFromJsonAsync<ImportacaoWhatsappDetalheResponse>())!;

        (await client.PostAsJsonAsync(
            $"/api/v1/importacoes-whatsapp/itens/{detalhe.Itens.Single().Id}/confirmar",
            new { observacao = "ok", contaGerencialId, pagadorId })).EnsureSuccessStatusCode();

        var corpoAprovacao = new { recebedorFaturaId, pagadorFaturaId = pagadorId, cartaoIds = new[] { cartaoId } };
        var aprovar = await client.PostAsJsonAsync($"/api/v1/importacoes-whatsapp/{detalhe.Id}/confirmar", corpoAprovacao);
        aprovar.StatusCode.Should().Be(HttpStatusCode.OK, await aprovar.Content.ReadAsStringAsync());

        Guid contaFaturaId;
        await using (var scope = factory.Services.CreateWorkspaceAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
            contaFaturaId = await db.ContasPagar
                .Where(x => x.OrigemImportacaoWhatsappId == detalhe.Id && x.FaturaCartaoId.HasValue && !x.CartaoId.HasValue)
                .Select(x => x.Id)
                .SingleAsync();
        }

        var liquidar = await client.PostAsJsonAsync($"/api/v1/contas-pagar/{contaFaturaId}/liquidar", new
        {
            dataLiquidacao = "2026-05-15",
            contaBancariaId,
            valorLiquidacao = 300m,
            atualizarValorConta = false
        });
        liquidar.StatusCode.Should().Be(HttpStatusCode.OK, await liquidar.Content.ReadAsStringAsync());

        var reabrir = await client.PostAsync($"/api/v1/importacoes-whatsapp/{detalhe.Id}/reabrir", null);
        reabrir.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await reabrir.Content.ReadAsStringAsync()).Should().Contain("liquidad");

        var completar = await client.PostAsJsonAsync(
            $"/api/v1/importacoes-whatsapp/{detalhe.Id}/completar-fechamento-fatura", corpoAprovacao);
        completar.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        await using (var scope = factory.Services.CreateWorkspaceAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
            var contaFatura = await db.ContasPagar.AsNoTracking().SingleOrDefaultAsync(x => x.Id == contaFaturaId);
            contaFatura.Should().NotBeNull();
            contaFatura!.StatusContaId.Should().Be(StatusConta.LiquidadaId);
            (await db.MovimentacoesFinanceiras.AsNoTracking().AnyAsync(x => x.ContaPagarId == contaFaturaId))
                .Should().BeTrue();
            (await db.ImportacoesWhatsapp.AsNoTracking().SingleAsync(x => x.Id == detalhe.Id)).Status
                .Should().Be(StatusImportacaoWhatsapp.Confirmado);
        }
    }

    private static async Task<Guid> PostIdAsync(HttpClient client, string url, object body)
    {
        var response = await client.PostAsJsonAsync(url, body);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<IdResponse>())!.Id;
    }

    private sealed record IdResponse(Guid Id);

    private sealed class FixedTypedImportSuggestionService(
        TipoSugestaoImportacaoWhatsapp tipoSugestao,
        string payloadJson) : IImportSuggestionService
    {
        public Task<IReadOnlyCollection<ImportSuggestionItem>> GenerateAsync(
            ImportSuggestionRequest request,
            CancellationToken cancellationToken)
        {
            IReadOnlyCollection<ImportSuggestionItem> items = [new(tipoSugestao, payloadJson)];
            return Task.FromResult(items);
        }
    }
}
