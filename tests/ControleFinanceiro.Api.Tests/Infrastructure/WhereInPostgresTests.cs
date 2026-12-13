using ControleFinanceiro.Api.Tests.Financeiro;
using ControleFinanceiro.Application.Common.Extensions;
using ControleFinanceiro.Application.Common.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ControleFinanceiro.Api.Tests.Infrastructure;

/// <summary>PERF-10: <c>WhereIn</c> com lista grande precisa ser traduzido pelo provider real.</summary>
public sealed class WhereInPostgresTests(CustomWebApplicationFactory factory)
    : IClassFixture<CustomWebApplicationFactory>
{
    [Fact]
    public async Task WhereIn_ComMaisDe50Valores_DeveSerTraduzidoEFiltrarNoBanco()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        await FinancialFixtureSeed.CreateAsync(client);
        using var scope = factory.Services.CreateWorkspaceScope();
        var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
        var existentes = await db.ContasGerenciais.Select(x => x.Id).ToListAsync();
        var ids = existentes.Take(1).Concat(Enumerable.Range(0, 80).Select(_ => Guid.NewGuid())).ToList();

        var resultado = await db.ContasGerenciais.WhereIn(x => x.Id, ids).Select(x => x.Id).ToListAsync();

        resultado.Should().BeEquivalentTo(existentes.Take(1));
    }

    [Fact]
    public async Task WhereIn_Anulavel_ComMaisDe50Valores_DeveSerTraduzido()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        await FinancialFixtureSeed.CreateAsync(client);
        using var scope = factory.Services.CreateWorkspaceScope();
        var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
        var ids = Enumerable.Range(0, 80).Select(_ => Guid.NewGuid()).ToList();

        var resultado = await db.ContasPagar.WhereIn(x => x.CartaoId, ids).ToListAsync();

        resultado.Should().BeEmpty();
    }
}
