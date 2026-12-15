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
        // O convidado ainda não é membro da família: o convite é lido pelo hash do token ou pelo e-mail do
        // destinatário. Listagem e revogação do lado da família filtram por FamiliaId (FamiliaAppService).
        "ConviteFamilia",
        // A associação usuário-família é o que define o workspace: é lida no login e na troca de família,
        // antes de haver workspace corrente, sempre filtrando pelo UsuarioId e/ou FamiliaId explícitos.
        "MembroFamilia",
        // A trilha de auditoria não é lida por nenhum endpoint; o FamiliaId (anulável: há linhas sem família,
        // como as de usuário) existe para a limpeza por retenção e para anonimizar a trilha de uma família
        // expurgada (LGPD), sempre com a família explícita e sem workspace corrente.
        "AuditTrailEntry",
        // Retrato para "Desfazer": lido só pelo DesfazerOperacaoService, sempre filtrando pela família corrente
        // explicitamente; expurgado em uma hora.
        "RegistroDesfazer",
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
            "entidade com FamiliaId fora do filtro global vaza entre famílias; torne-a ITenantEntity ou justifique na lista ({0})",
            string.Join(", ", semFiltro));
    }
}
