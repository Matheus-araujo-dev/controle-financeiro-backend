using System.Reflection;
using ControleFinanceiro.Api.Configuration;
using ControleFinanceiro.Api.Controllers;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.AspNetCore.RateLimiting;

namespace ControleFinanceiro.Api.Tests.Identidade;

/// <summary>
/// Login e refresh/logout têm cotas separadas: uma rajada de refreshes (várias abas, ou outra
/// pessoa no mesmo IP) não pode fazer o login seguinte receber 429. O rate limiter fica
/// desligado no ambiente Testing, então o contrato é verificado pelos atributos e pelas cotas.
/// </summary>
public sealed class AuthRateLimitTests
{
    [Theory]
    [InlineData(nameof(AuthController.LoginComGoogle), RateLimitPolicies.LoginPolicy)]
    [InlineData(nameof(AuthController.Refresh), RateLimitPolicies.SessaoPolicy)]
    [InlineData(nameof(AuthController.Logout), RateLimitPolicies.SessaoPolicy)]
    public void Endpoint_UsaPoliticaPropria(string metodo, string politicaEsperada)
    {
        var acao = typeof(AuthController).GetMethod(metodo)!;

        acao.GetCustomAttribute<EnableRateLimitingAttribute>()!.PolicyName.Should().Be(politicaEsperada);
        RateLimitPolicies.Policies.Should().ContainKey(politicaEsperada);
    }

    [Fact]
    public void Controller_NaoCompartilhaUmaPoliticaUnicaEntreLoginERefresh()
    {
        typeof(AuthController).GetCustomAttribute<EnableRateLimitingAttribute>().Should().BeNull();
        RateLimitPolicies.LoginPolicy.Should().NotBe(RateLimitPolicies.SessaoPolicy);
    }

    [Fact]
    public void TodasAsAcoesDoAuth_TemPoliticaDeRateLimit()
    {
        var acoes = typeof(AuthController)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(m => m.GetCustomAttributes<HttpMethodAttribute>().Any());

        acoes.Should().OnlyContain(m => m.GetCustomAttribute<EnableRateLimitingAttribute>() != null);
    }

    [Fact]
    public void Cotas_LoginContraForcaBrutaERefreshFolgadoParaVariasAbas()
    {
        var login = RateLimitPolicies.Policies[RateLimitPolicies.LoginPolicy];
        var sessao = RateLimitPolicies.Policies[RateLimitPolicies.SessaoPolicy];

        login.PermitLimit.Should().Be(10);
        login.Window.Should().Be(TimeSpan.FromMinutes(1));
        sessao.PermitLimit.Should().Be(30);
        sessao.Window.Should().Be(TimeSpan.FromMinutes(1));
        login.QueueLimit.Should().Be(0);
    }
}
