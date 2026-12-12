using System.Net;
using System.Net.Http.Json;
using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Contracts.Conciliacao;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ControleFinanceiro.Api.Tests.Financeiro;

/// <summary>LOG-08: conciliar um item bancário valida a movimentação informada.</summary>
public sealed class ConciliacaoBancariaVinculoTests(CustomWebApplicationFactory factory) : IClassFixture<CustomWebApplicationFactory>
{
    [Fact]
    public async Task Conciliar_ValidaExistenciaContaBancariaEUnicidadeDaMovimentacao()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        var outraConta = await CriarContaBancariaAsync(client, "Outra conta");

        var movimentacaoDaConta = await LiquidarDespesaAsync(client, fixture, fixture.ContaBancariaId, 10.50m);
        var movimentacaoDeOutraConta = await LiquidarDespesaAsync(client, fixture, outraConta, 10.50m);

        var sessao = await ImportarAsync(client, fixture.ContaBancariaId,
            "Data;Descricao;Valor;Documento\n07/04/2026;Mercado;-10,50;1\n07/04/2026;Mercado 2;-10,50;2\n08/04/2026;Outro;-3,00;3\nSaldo do dia;;;");
        sessao.LinhasIgnoradas.Should().Be(1, "linhas que não viram transação são informadas (LOG-09)");
        var itens = sessao.Itens.OrderBy(i => i.Documento).ToArray();

        var inexistente = await ConciliarAsync(client, sessao.Id, itens[0].Id, Guid.NewGuid());
        inexistente.StatusCode.Should().Be(HttpStatusCode.BadRequest, await inexistente.Content.ReadAsStringAsync());

        var deOutraConta = await ConciliarAsync(client, sessao.Id, itens[0].Id, movimentacaoDeOutraConta);
        deOutraConta.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        (await ConciliarAsync(client, sessao.Id, itens[0].Id, movimentacaoDaConta)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        // Repetir o mesmo vínculo é idempotente.
        (await ConciliarAsync(client, sessao.Id, itens[0].Id, movimentacaoDaConta)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        var duplicada = await ConciliarAsync(client, sessao.Id, itens[1].Id, movimentacaoDaConta);
        duplicada.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var detalhe = (await client.GetFromJsonAsync<ConciliacaoDetalheResponse>($"/api/v1/conciliacoes/{sessao.Id}"))!;
        detalhe.Itens.Single(i => i.Id == itens[1].Id).Status.Should().Be("Pendente");
        detalhe.ItensConciliados.Should().Be(1);

        // Item já ignorado não pode ser conciliado: regra de negócio, não 500.
        (await client.PatchAsync($"/api/v1/conciliacoes/{sessao.Id}/itens/{itens[2].Id}/ignorar", null)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        var ignorado = await ConciliarAsync(client, sessao.Id, itens[2].Id, null);
        ((int)ignorado.StatusCode).Should().BeOneOf(400, 422);
    }

    private static Task<HttpResponseMessage> ConciliarAsync(HttpClient client, Guid sessao, Guid item, Guid? movimentacaoId) =>
        client.PatchAsJsonAsync($"/api/v1/conciliacoes/{sessao}/itens/{item}/conciliar", new { movimentacaoId });

    private static async Task<ConciliacaoDetalheResponse> ImportarAsync(HttpClient client, Guid contaBancariaId, string csv)
    {
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent(contaBancariaId.ToString()), "contaBancariaId");
        form.Add(new StringContent(csv), "arquivo", "extrato.csv");
        var result = await client.PostAsync("/api/v1/conciliacoes", form);
        result.StatusCode.Should().Be(HttpStatusCode.Created, await result.Content.ReadAsStringAsync());
        return (await result.Content.ReadFromJsonAsync<ConciliacaoDetalheResponse>())!;
    }

    private static async Task<Guid> CriarContaBancariaAsync(HttpClient client, string nome)
    {
        var response = await client.PostAsJsonAsync("/api/v1/contas-bancarias", new
        {
            nome,
            banco = "Banco Exemplo",
            agencia = "0002",
            numeroConta = "99999-6",
            tipoConta = "Corrente",
            saldoInicial = 1000m,
            dataSaldoInicial = "2026-04-01",
            ativo = true
        });
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<IdDto>())!.Id;
    }

    private async Task<Guid> LiquidarDespesaAsync(HttpClient client, FinancialFixtureSeed.FixtureIds fixture, Guid contaBancariaId, decimal valor)
    {
        var conta = await client.PostAsJsonAsync("/api/v1/contas-pagar", new
        {
            dataEmissao = "2026-04-04",
            recebedorId = fixture.RecebedorId,
            dataVencimento = "2026-04-20",
            formaPagamentoId = fixture.FormaPagamentoManualId,
            valorOriginal = valor,
            valorDesconto = 0m,
            valorJuros = 0m,
            valorMulta = 0m,
            quantidadeParcelas = 1,
            descricao = "Despesa conciliacao",
            rateios = new[] { new { contaGerencialId = fixture.ContaGerencialDespesaId, valor } }
        });
        conta.EnsureSuccessStatusCode();
        var contaId = (await conta.Content.ReadFromJsonAsync<IdDto>())!.Id;

        var liquidacao = await client.PostAsJsonAsync($"/api/v1/contas-pagar/{contaId}/liquidar", new
        {
            dataLiquidacao = "2026-04-07",
            contaBancariaId,
            valorLiquidacao = valor,
            atualizarValorConta = true
        });
        liquidacao.StatusCode.Should().Be(HttpStatusCode.OK, await liquidacao.Content.ReadAsStringAsync());

        await using var scope = factory.Services.CreateWorkspaceAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
        return await db.MovimentacoesFinanceiras.AsNoTracking()
            .Where(m => m.ContaPagarId == contaId)
            .Select(m => m.Id)
            .SingleAsync();
    }

    private sealed record IdDto(Guid Id);
}
