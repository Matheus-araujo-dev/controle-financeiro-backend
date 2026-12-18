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

    [Fact]
    public async Task CriarContaPagar_MesmaIdempotencyKey_NaoDuplicaEDevolveAMesmaConta()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var f = await FinancialFixtureSeed.CreateAsync(client);
        var corpo = new
        {
            dataEmissao = MesAtual,
            recebedorId = f.RecebedorId,
            dataVencimento = MesAtual.AddDays(9),
            formaPagamentoId = f.FormaPagamentoManualId,
            valorOriginal = 100m,
            quantidadeParcelas = 1,
            descricao = "Aluguel",
            rateios = new[] { new { contaGerencialId = f.ContaGerencialDespesaId, valor = 100m } }
        };
        var chave = Guid.NewGuid().ToString();

        // Duplo clique: duas requisições simultâneas e um reenvio posterior com a mesma chave.
        var respostas = await Task.WhenAll(
            EnviarComChave(client, "/api/v1/contas-pagar", corpo, chave),
            EnviarComChave(client, "/api/v1/contas-pagar", corpo, chave));
        var reenvio = await EnviarComChave(client, "/api/v1/contas-pagar", corpo, chave);

        respostas.Append(reenvio).Should().OnlyContain(r => r.StatusCode == HttpStatusCode.Created);
        var ids = new List<Guid>();
        foreach (var resposta in respostas.Append(reenvio))
        {
            var conta = await resposta.Content.ReadFromJsonAsync<IdResponse>();
            ids.Add(conta!.Id);
        }

        ids.Distinct().Should().ContainSingle();
        using var scope = Scope();
        var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
        (await db.ContasPagar.CountAsync()).Should().Be(1);

        // Chave diferente é outra criação: a conta igual gera o aviso de duplicata (409) e só é
        // criada com criarMesmoAssim=true.
        (await EnviarComChave(client, "/api/v1/contas-pagar", corpo, Guid.NewGuid().ToString())).StatusCode
            .Should().Be(HttpStatusCode.Conflict);
        var confirmado = System.Text.Json.JsonSerializer.SerializeToNode(corpo, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))!.AsObject();
        confirmado["criarMesmoAssim"] = true;
        (await EnviarComChave(client, "/api/v1/contas-pagar", confirmado, Guid.NewGuid().ToString())).StatusCode
            .Should().Be(HttpStatusCode.Created);
        (await db.ContasPagar.CountAsync()).Should().Be(2);
    }

    [Fact]
    public async Task CriarContaReceber_MesmaIdempotencyKey_NaoDuplica()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var f = await FinancialFixtureSeed.CreateAsync(client);
        var corpo = new
        {
            dataEmissao = MesAtual,
            pagadorId = f.PagadorId,
            dataVencimento = MesAtual.AddDays(9),
            formaPagamentoId = f.FormaPagamentoManualId,
            valorOriginal = 100m,
            quantidadeParcelas = 1,
            descricao = "Reembolso",
            rateios = new[] { new { contaGerencialId = f.ContaGerencialReceitaId, valor = 100m } }
        };
        var chave = Guid.NewGuid().ToString();

        var primeira = await EnviarComChave(client, "/api/v1/contas-receber", corpo, chave);
        var segunda = await EnviarComChave(client, "/api/v1/contas-receber", corpo, chave);

        primeira.StatusCode.Should().Be(HttpStatusCode.Created);
        segunda.StatusCode.Should().Be(HttpStatusCode.Created);
        (await segunda.Content.ReadFromJsonAsync<IdResponse>())!.Id
            .Should().Be((await primeira.Content.ReadFromJsonAsync<IdResponse>())!.Id);
        using var scope = Scope();
        var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
        (await db.ContasReceber.CountAsync()).Should().Be(1);
    }

    [Fact]
    public async Task CriarContaReceber_MesmaChaveComOutroCorpo_Retorna422ENaoCria()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var f = await FinancialFixtureSeed.CreateAsync(client);
        object Corpo(decimal valor) => new
        {
            dataEmissao = MesAtual,
            pagadorId = f.PagadorId,
            dataVencimento = MesAtual.AddDays(9),
            formaPagamentoId = f.FormaPagamentoManualId,
            valorOriginal = valor,
            quantidadeParcelas = 1,
            descricao = "Reembolso",
            rateios = new[] { new { contaGerencialId = f.ContaGerencialReceitaId, valor } }
        };
        var chave = Guid.NewGuid().ToString();

        var primeira = await EnviarComChave(client, "/api/v1/contas-receber", Corpo(100m), chave);
        var outroCorpo = await EnviarComChave(client, "/api/v1/contas-receber", Corpo(250m), chave);
        var repeticao = await EnviarComChave(client, "/api/v1/contas-receber", Corpo(100m), chave);

        primeira.StatusCode.Should().Be(HttpStatusCode.Created);
        outroCorpo.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, await outroCorpo.Content.ReadAsStringAsync());
        (await outroCorpo.Content.ReadAsStringAsync()).Should().Contain("outro conteúdo");
        repeticao.StatusCode.Should().Be(HttpStatusCode.Created);
        using var scope = Scope();
        var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
        (await db.ContasReceber.CountAsync()).Should().Be(1);
    }

    [Fact]
    public async Task ChaveGravadaAntesDoHash_SemHashCorpo_ContinuaDevolvendoORecurso()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var f = await FinancialFixtureSeed.CreateAsync(client);
        var corpo = new
        {
            dataEmissao = MesAtual,
            pagadorId = f.PagadorId,
            dataVencimento = MesAtual.AddDays(9),
            formaPagamentoId = f.FormaPagamentoManualId,
            valorOriginal = 100m,
            quantidadeParcelas = 1,
            descricao = "Reembolso",
            rateios = new[] { new { contaGerencialId = f.ContaGerencialReceitaId, valor = 100m } }
        };
        var chave = Guid.NewGuid().ToString();
        var primeira = await EnviarComChave(client, "/api/v1/contas-receber", corpo, chave);
        using (var scope = Scope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ControleFinanceiro.Infrastructure.Persistence.AppDbContext>();
            await db.Database.ExecuteSqlRawAsync("UPDATE chaves_idempotencia SET \"HashCorpo\" = NULL");
        }

        var segunda = await EnviarComChave(client, "/api/v1/contas-receber", corpo with { descricao = "Outro texto" }, chave);

        segunda.StatusCode.Should().Be(HttpStatusCode.Created);
        (await segunda.Content.ReadFromJsonAsync<IdResponse>())!.Id
            .Should().Be((await primeira.Content.ReadFromJsonAsync<IdResponse>())!.Id);
    }

    private static Task<HttpResponseMessage> EnviarComChave(HttpClient client, string url, object corpo, string chave)
    {
        var requisicao = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(corpo) };
        requisicao.Headers.Add("Idempotency-Key", chave);
        return client.SendAsync(requisicao);
    }

    private sealed record IdResponse(Guid Id);
}
