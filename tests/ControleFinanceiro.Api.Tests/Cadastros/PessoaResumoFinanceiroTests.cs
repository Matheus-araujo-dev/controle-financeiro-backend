using System.Net;
using System.Net.Http.Json;
using ControleFinanceiro.Api.Tests.Financeiro;
using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Contracts.Cadastros.Pessoas;
using FluentAssertions;

namespace ControleFinanceiro.Api.Tests.Cadastros;

/// <summary>API-13 (frontend): o resumo da pessoa conta as duas direções, do ponto de vista dela.</summary>
public sealed class PessoaResumoFinanceiroTests(CustomWebApplicationFactory factory) : IClassFixture<CustomWebApplicationFactory>
{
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
}
