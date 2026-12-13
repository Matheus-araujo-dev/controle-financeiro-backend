using System.Net;
using System.Net.Http.Json;
using ControleFinanceiro.Api.Tests.Financeiro;
using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Contracts.Cadastros.Pessoas;
using ControleFinanceiro.Contracts.Financeiro.ContasPagar;
using ControleFinanceiro.Contracts.Financeiro.ContasReceber;
using ControleFinanceiro.Contracts.Financeiro.Common;
using FluentAssertions;

namespace ControleFinanceiro.Api.Tests.Cadastros;

/// <summary>
/// TST-06: os totais de /pessoas/{id}/resumo-financeiro (pendente, pago, vencido, cancelada fora).
/// API-13: o resumo também conta as duas direções, do ponto de vista da pessoa.
/// </summary>
public sealed class PessoaResumoFinanceiroTests(CustomWebApplicationFactory factory) : IClassFixture<CustomWebApplicationFactory>
{
    private static readonly DateOnly Hoje = DateOnly.FromDateTime(DateTime.Today);

    [Fact]
    public async Task Resumo_SomaPendenteVencidoELiquidado_EIgnoraCanceladas()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var f = await FinancialFixtureSeed.CreateAsync(client);

        await client.CriarContaPagarAsync(ApiTestClient.NovaContaPagar(f, 100m, Hoje.AddDays(-20), Hoje.AddDays(-5), "Vencida"));
        await client.CriarContaPagarAsync(ApiTestClient.NovaContaPagar(f, 200m, Hoje, Hoje.AddDays(10), "A vencer"));
        var paga = await client.CriarContaPagarAsync(ApiTestClient.NovaContaPagar(f, 50m, Hoje.AddDays(-3), Hoje.AddDays(-1), "Paga"));
        (await client.EnviarAsync($"/api/v1/contas-pagar/{paga.Id}/liquidar",
            new LiquidarContaPagarRequest(50m, Hoje.AddDays(-1), f.ContaBancariaId))).EnsureSuccessStatusCode();
        var cancelada = await client.CriarContaPagarAsync(ApiTestClient.NovaContaPagar(f, 999m, Hoje, Hoje.AddDays(3), "Cancelada"));
        (await client.PostAsync($"/api/v1/contas-pagar/{cancelada.Id}/cancelar", content: null)).EnsureSuccessStatusCode();

        var resumo = await client.ObterAsync<PessoaResumoFinanceiroResponse>($"/api/v1/pessoas/{f.RecebedorId}/resumo-financeiro");

        resumo.PessoaId.Should().Be(f.RecebedorId);
        resumo.TotalAPagarPendente.Should().Be(300m);
        resumo.TotalAPagarVencido.Should().Be(100m);
        resumo.TotalPago.Should().Be(50m);
        resumo.QuantidadeContasPagar.Should().Be(3);
        resumo.TotalAReceberPendente.Should().Be(0m);
        resumo.QuantidadeContasReceber.Should().Be(0);
        resumo.ContasRecentes.Select(c => (c.Descricao, c.Status)).Should().BeEquivalentTo(new[]
        {
            ("A vencer", "Pendente"),
            ("Vencida", "Vencida"),
            ("Paga", "Liquidada")
        });
        resumo.ContasRecentes.Select(c => c.DataVencimento).Should().BeInDescendingOrder();
    }

    [Fact]
    public async Task Resumo_DoPagador_SomaContasAReceber()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var f = await FinancialFixtureSeed.CreateAsync(client);

        var pendente = await NovaContaReceberAsync(client, f, 400m, Hoje.AddDays(5), "Receber futuro");
        var atrasada = await NovaContaReceberAsync(client, f, 70m, Hoje.AddDays(-2), "Receber atrasado");
        var recebida = await NovaContaReceberAsync(client, f, 150m, Hoje.AddDays(-1), "Recebido");
        (await client.EnviarAsync($"/api/v1/contas-receber/{recebida}/liquidar",
            new LiquidarContaReceberRequest(150m, Hoje, f.ContaBancariaId))).EnsureSuccessStatusCode();

        var resumo = await client.ObterAsync<PessoaResumoFinanceiroResponse>($"/api/v1/pessoas/{f.PagadorId}/resumo-financeiro");

        resumo.TotalAReceberPendente.Should().Be(470m);
        resumo.TotalAReceberVencido.Should().Be(70m);
        resumo.TotalRecebido.Should().Be(150m);
        resumo.QuantidadeContasReceber.Should().Be(3);
        resumo.ContasRecentes.Should().OnlyContain(c => c.Tipo == "ContaReceber");
        resumo.ContasRecentes.Single(c => c.Id == recebida).Status.Should().Be("Recebida");
        resumo.ContasRecentes.Single(c => c.Id == atrasada).Status.Should().Be("Vencida");
        resumo.ContasRecentes.Single(c => c.Id == pendente).Status.Should().Be("Pendente");
    }

    [Fact]
    public async Task Resumo_PessoaInexistente_Retorna404()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();

        (await client.GetAsync($"/api/v1/pessoas/{Guid.NewGuid()}/resumo-financeiro")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Resumo_DeveSepararOQueAPessoaDeveDoQueElaTemAReceber()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var f = await FinancialFixtureSeed.CreateAsync(client);
        var pessoa = f.PagadorId;

        async Task CriarPagarAsync(Guid? pagadorId, Guid recebedorId, decimal valor)
        {
            var r = await client.PostAsJsonAsync("/api/v1/contas-pagar", new
            {
                dataEmissao = "2030-01-01", pagadorId, recebedorId, dataVencimento = "2030-01-20",
                formaPagamentoId = f.FormaPagamentoManualId, valorOriginal = valor, quantidadeParcelas = 1,
                descricao = $"Pagar {valor}",
                rateios = new[] { new { contaGerencialId = f.ContaGerencialDespesaId, valor } }
            });
            r.StatusCode.Should().Be(HttpStatusCode.Created, await r.Content.ReadAsStringAsync());
        }

        async Task CriarReceberAsync(Guid pagadorId, Guid? recebedorId, decimal valor)
        {
            var r = await client.PostAsJsonAsync("/api/v1/contas-receber", new
            {
                dataEmissao = "2030-01-01", pagadorId, recebedorId, dataVencimento = "2030-01-20",
                formaPagamentoId = f.FormaPagamentoManualId, valorOriginal = valor, quantidadeParcelas = 1,
                descricao = $"Receber {valor}",
                rateios = new[] { new { contaGerencialId = f.ContaGerencialReceitaId, valor } }
            });
            r.StatusCode.Should().Be(HttpStatusCode.Created, await r.Content.ReadAsStringAsync());
        }

        await CriarPagarAsync(pessoa, f.RecebedorId, 100m);   // a pessoa paga
        await CriarPagarAsync(null, pessoa, 40m);             // a pessoa recebe
        await CriarReceberAsync(pessoa, null, 70m);           // a pessoa paga
        await CriarReceberAsync(f.RecebedorId, pessoa, 25m);  // a pessoa recebe
        await CriarPagarAsync(null, f.RecebedorId, 999m);     // não envolve a pessoa

        var resumo = await client.GetFromJsonAsync<PessoaResumoFinanceiroResponse>($"/api/v1/pessoas/{pessoa}/resumo-financeiro");

        resumo!.APagar.Should().BeEquivalentTo(new PessoaResumoDirecaoResponse(170m, 0m, 0m, 2));
        resumo.AReceber.Should().BeEquivalentTo(new PessoaResumoDirecaoResponse(65m, 0m, 0m, 2));
        resumo.ContasRecentes.Should().HaveCount(4);
        resumo.ContasRecentes.Count(c => c.Direcao == "APagar").Should().Be(2);
    }

    private static async Task<Guid> NovaContaReceberAsync(
        HttpClient client, FinancialFixtureSeed.FixtureIds f, decimal valor, DateOnly vencimento, string descricao)
    {
        var request = new CriarContaReceberRequest(
            NumeroDocumento: null,
            DataEmissao: vencimento.AddDays(-10),
            RecebedorId: null,
            PagadorId: f.PagadorId,
            DataVencimento: vencimento,
            FormaPagamentoId: f.FormaPagamentoManualId,
            CartaoId: null,
            ContaBancariaId: null,
            DataLiquidacao: null,
            ValorOriginal: valor,
            ValorDesconto: 0m,
            ValorJuros: 0m,
            ValorMulta: 0m,
            QuantidadeParcelas: 1,
            Descricao: descricao,
            Observacao: null,
            Rateios: [new RateioRequest(f.ContaGerencialReceitaId, valor)],
            Recorrencia: null);
        var resposta = await client.EnviarAsync("/api/v1/contas-receber", request);
        return (await resposta.LerAsync<ContaReceberDetalheResponse>()).Id;
    }
}
