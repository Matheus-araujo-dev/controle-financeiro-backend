using ControleFinanceiro.Application.Common.Cache;
using ControleFinanceiro.Application.Common.FeatureFlags;
using ControleFinanceiro.Application.FinanceAI.Tools;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;

namespace ControleFinanceiro.Api.Tests.Infrastructure;

/// <summary>
/// ARQ-16: o registro de DI deixou de ser "tudo que termina em Service"; este teste garante que
/// nenhum controller ou ferramenta do agente ficou com dependência sem registro.
/// </summary>
public sealed class InjecaoDependenciasTests(CustomWebApplicationFactory factory) : IClassFixture<CustomWebApplicationFactory>
{
    [Fact]
    public async Task TodosOsControllers_SaoResolvidos()
    {
        var controllers = typeof(Program).Assembly.GetTypes()
            .Where(t => t is { IsClass: true, IsAbstract: false } && typeof(ControllerBase).IsAssignableFrom(t))
            .ToList();
        controllers.Should().NotBeEmpty();

        await using var escopo = factory.Services.CreateWorkspaceAsyncScope();
        foreach (var controller in controllers)
        {
            var criar = () => ActivatorUtilities.CreateInstance(escopo.ServiceProvider, controller);
            criar.Should().NotThrow(controller.Name);
        }
    }

    [Fact]
    public async Task TodasAsFerramentasDoAgente_SaoResolvidas()
    {
        await using var escopo = factory.Services.CreateWorkspaceAsyncScope();

        var ferramentas = escopo.ServiceProvider.GetServices<IFinanceTool>().ToList();

        ferramentas.Should().NotBeEmpty();
        ferramentas.Select(f => f.Name).Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public void ServicosComCicloDeVidaProprio_NaoSaoReRegistradosComoScoped()
    {
        using var escopo = factory.Services.CreateScope();
        var a = factory.Services.GetRequiredService<IFeatureFlagService>();
        var b = factory.Services.GetRequiredService<IFeatureFlagService>();
        a.Should().BeSameAs(b, "feature flags são singleton (AddFeatureFlags)");

        // O tipo concreto não pode ganhar um segundo registro Scoped pela convenção.
        factory.Services.GetService<InMemoryFeatureFlagService>().Should().BeNull();
        escopo.ServiceProvider.GetService<LookupCacheService>().Should().BeNull();
    }
}
