using System.Net;
using System.Net.Http.Json;
using ControleFinanceiro.Api.Configuration;
using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Application.Common.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace ControleFinanceiro.Api.Tests.Financeiro;

/// <summary>
/// INT-08: a conta (e a regra de recorrência) eram gravadas antes de validar o vínculo de origem;
/// o 400 deixava a conta no banco e o reenvio criava a segunda.
/// </summary>
public sealed class CriacaoContaAtomicaTests(CustomWebApplicationFactory factory)
    : IClassFixture<CustomWebApplicationFactory>
{
    private static DateOnly MesAtual => new(DatasNegocio.Hoje.Year, DatasNegocio.Hoje.Month, 1);

    private IServiceScope Scope()
    {
        var scope = factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<IAppDbContext>().DefinirFamiliaCorrente(
            scope.ServiceProvider.GetRequiredService<IOptions<AuthOptions>>().Value.DevelopmentFamiliaId);
        return scope;
    }

    [Fact]
    public async Task CriarContaPagar_VinculoDeOrigemInexistente_NaoGravaContaNemRegra()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var f = await FinancialFixtureSeed.CreateAsync(client);

        var resposta = await client.PostAsJsonAsync("/api/v1/contas-pagar", new
        {
            dataEmissao = MesAtual,
            recebedorId = f.RecebedorId,
            dataVencimento = MesAtual.AddDays(9),
            formaPagamentoId = f.FormaPagamentoManualId,
            valorOriginal = 100m,
            quantidadeParcelas = 1,
            descricao = "Aluguel",
            rateios = new[] { new { contaGerencialId = f.ContaGerencialDespesaId, valor = 100m } },
            recorrencia = new
            {
                tipoPeriodicidade = "Mensal", tipoDia = "DiaFixo", diaOrdemMensal = 10,
                dataInicio = MesAtual.AddDays(9), permiteEdicaoOcorrenciaIndividual = true
            },
            contaVinculadaOrigemId = Guid.NewGuid()
        });

        resposta.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await resposta.Content.ReadAsStringAsync()).Should().Contain("ContaVinculadaOrigemId");

        using var scope = Scope();
        var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
        (await db.ContasPagar.CountAsync()).Should().Be(0);
        (await db.RegrasRecorrencia.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task CriarContaReceber_VinculoDeOrigemInexistente_NaoGravaConta()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var f = await FinancialFixtureSeed.CreateAsync(client);

        var resposta = await client.PostAsJsonAsync("/api/v1/contas-receber", new
        {
            dataEmissao = MesAtual,
            pagadorId = f.PagadorId,
            dataVencimento = MesAtual.AddDays(9),
            formaPagamentoId = f.FormaPagamentoManualId,
            valorOriginal = 100m,
            quantidadeParcelas = 1,
            descricao = "Reembolso",
            rateios = new[] { new { contaGerencialId = f.ContaGerencialReceitaId, valor = 100m } },
            contaVinculadaOrigemId = Guid.NewGuid()
        });

        resposta.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        using var scope = Scope();
        var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
        (await db.ContasReceber.CountAsync()).Should().Be(0);
    }
}
