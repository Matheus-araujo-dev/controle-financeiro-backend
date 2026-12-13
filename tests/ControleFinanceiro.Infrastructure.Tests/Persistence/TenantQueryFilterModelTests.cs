using ControleFinanceiro.Infrastructure.Persistence;
using ControleFinanceiro.SharedKernel.Common;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace ControleFinanceiro.Infrastructure.Tests.Persistence;

/// <summary>
/// TST-01: o filtro global de tenant tem que cobrir toda entidade de família. Uma entidade nova que
/// implemente <see cref="ITenantEntity"/> sem filtro, ou que tenha FamiliaId sem ser tenant, quebra aqui.
/// </summary>
public sealed class TenantQueryFilterModelTests
{
    /// <summary>
    /// Entidades com coluna FamiliaId que, de propósito, não são tenant porque são lidas antes de existir um
    /// workspace, e por isso sempre consultadas pelo FamiliaId explícito.
    /// </summary>
    private static readonly HashSet<string> ComFamiliaIdSemFiltroPorDesenho = new(StringComparer.Ordinal)
    {
        // A autenticação por API key procura a chave pelo hash antes de saber a família;
        // ApiKeyAppService filtra listagem e revogação por FamiliaId.
        "ApiKey",
    };

    private static IModel Modelo()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql("Host=localhost;Database=test;Username=postgres;Password=postgres")
            .Options;
        using var context = new AppDbContext(options);
        return context.Model;
    }

    public static TheoryData<string> EntidadesTenant()
    {
        var dados = new TheoryData<string>();
        foreach (var tipo in Modelo().GetEntityTypes()
                     .Where(e => typeof(ITenantEntity).IsAssignableFrom(e.ClrType) && !e.IsOwned())
                     .Select(e => e.ClrType.Name)
                     .Distinct()
                     .Order(StringComparer.Ordinal))
        {
            dados.Add(tipo);
        }

        return dados;
    }

    [Fact]
    public void Modelo_DeveTerVariasEntidadesTenant()
    {
        EntidadesTenant().Count.Should().BeGreaterThan(30, "o modelo tem dezenas de entidades de família");
    }

    [Theory]
    [MemberData(nameof(EntidadesTenant))]
    public void EntidadeTenant_DeveTerFiltroGlobalPorFamiliaEIndice(string entidade)
    {
        var entityType = Modelo().GetEntityTypes().Single(e => e.ClrType.Name == entidade && !e.IsOwned());

        var filtros = entityType.GetDeclaredQueryFilters();
        filtros.Should().NotBeEmpty($"{entidade} é ITenantEntity e precisa do filtro global de família");
        filtros.Select(f => f.Expression!.ToString()).Should().Contain(
            expressao => expressao.Contains(nameof(ITenantEntity.FamiliaId), StringComparison.Ordinal),
            $"o filtro de {entidade} tem que comparar o FamiliaId com o workspace corrente");

        entityType.GetIndexes().Should().Contain(
            i => i.Properties.Count >= 1 && i.Properties[0].Name == nameof(ITenantEntity.FamiliaId),
            $"{entidade} precisa de índice começando por FamiliaId");
    }

    [Fact]
    public void EntidadeComFamiliaId_DeveSerTenantOuEstarJustificada()
    {
        var semFiltro = Modelo().GetEntityTypes()
            .Where(e => !e.IsOwned() && e.FindProperty(nameof(ITenantEntity.FamiliaId)) is not null)
            .Where(e => !typeof(ITenantEntity).IsAssignableFrom(e.ClrType))
            .Select(e => e.ClrType.Name)
            .Where(nome => !ComFamiliaIdSemFiltroPorDesenho.Contains(nome))
            .ToArray();

        semFiltro.Should().BeEmpty(
            "entidade com FamiliaId fora do filtro global vaza entre famílias; torne-a ITenantEntity ou justifique na lista");
    }
}
