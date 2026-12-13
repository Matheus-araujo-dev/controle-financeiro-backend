using System.Net;
using ControleFinanceiro.Api.Authentication;
using ControleFinanceiro.Api.Configuration;
using FluentAssertions;
using Microsoft.AspNetCore.Http;

namespace ControleFinanceiro.Api.Tests.Seguranca;

public sealed class ProxyReversoECookieTests
{
    [Fact]
    public void ProxyReverso_Padrao_DeveConfiarEmUmSaltoSemListaDeRedes()
    {
        var opcoes = new ProxyReversoOptions().CriarOpcoes();

        opcoes.ForwardLimit.Should().Be(1);
        opcoes.KnownIPNetworks.Should().BeEmpty();
        opcoes.KnownProxies.Should().BeEmpty();
    }

    [Fact]
    public void ProxyReverso_Configurado_DeveUsarSaltosERedesInformados()
    {
        var opcoes = new ProxyReversoOptions
        {
            MaximoSaltos = 2,
            RedesConhecidas = ["10.0.0.0/8"],
            ProxiesConhecidos = ["192.168.0.10"]
        }.CriarOpcoes();

        opcoes.ForwardLimit.Should().Be(2);
        opcoes.KnownIPNetworks.Should().ContainSingle(r => r.BaseAddress.Equals(IPAddress.Parse("10.0.0.0")) && r.PrefixLength == 8);
        opcoes.KnownProxies.Should().ContainSingle(p => p.Equals(IPAddress.Parse("192.168.0.10")));
    }

    [Theory]
    [InlineData(0, null)]
    [InlineData(1, "nao-e-rede")]
    public void ProxyReverso_ValorInvalido_DeveFalharNaSubida(int saltos, string? rede)
    {
        var acao = () => new ProxyReversoOptions
        {
            MaximoSaltos = saltos,
            RedesConhecidas = rede is null ? [] : [rede]
        }.CriarOpcoes();

        acao.Should().Throw<InvalidOperationException>();
    }

    [Theory]
    [InlineData(null, true, SameSiteMode.None)]
    [InlineData(null, false, SameSiteMode.Strict)]
    [InlineData("Lax", true, SameSiteMode.Lax)]
    [InlineData("strict", true, SameSiteMode.Strict)]
    [InlineData("None", false, SameSiteMode.None)]
    public void CookieRefresh_SameSite_DeveSeguirAConfiguracaoComPadraoAtual(string? configurado, bool producao, SameSiteMode esperado) =>
        RefreshTokenCookie.ResolverSameSite(configurado, producao).Should().Be(esperado);

    [Fact]
    public void CookieRefresh_SameSiteInvalido_DeveFalhar()
    {
        var acao = () => RefreshTokenCookie.ResolverSameSite("Talvez", true);
        acao.Should().Throw<InvalidOperationException>();
    }
}
