using ControleFinanceiro.Api.Extensions;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using ApiCorsOptions = ControleFinanceiro.Api.Configuration.CorsOptions;
using AspNetCorsOptions = Microsoft.AspNetCore.Cors.Infrastructure.CorsOptions;

namespace ControleFinanceiro.Api.Tests.Smoke;

/// <summary>
/// O modo de autenticação Development usa os cabeçalhos X-Debug-User e
/// X-Debug-Papel; sem eles na política de CORS o frontend local falha no
/// preflight. Fora de desenvolvimento eles não podem ser aceitos.
/// </summary>
public sealed class CorsCabecalhosDebugTests
{
    private const string SigningKey = "chave-de-teste-para-jwt-com-tamanho-suficiente-123456";

    [Theory]
    [InlineData("Development")]
    [InlineData("Testing")]
    public void ModoDevelopment_EmDesenvolvimento_PermiteCabecalhosDeDebug(string ambiente)
    {
        var headers = CabecalhosPermitidos(new() { ["Auth:Mode"] = "Development" }, ambiente);

        headers.Should().Contain(["X-Debug-User", "X-Debug-Papel"]);
        headers.Should().Contain(["Authorization", "Content-Type", "X-Api-Key"]);
    }

    [Fact]
    public void ModoDevelopment_ComCabecalhoDeUsuarioCustomizado_PermiteOCabecalhoConfigurado()
    {
        var headers = CabecalhosPermitidos(
            new() { ["Auth:Mode"] = "Development", ["Auth:DevelopmentUserHeader"] = "X-Usuario-Local" },
            "Development");

        headers.Should().Contain("X-Usuario-Local");
    }

    [Theory]
    [InlineData("Production")]
    [InlineData("Staging")]
    [InlineData("Development")]
    public void ModoSelfJwt_NaoPermiteCabecalhosDeDebug(string ambiente)
    {
        var headers = CabecalhosPermitidos(
            new() { ["Auth:Mode"] = "SelfJwt", ["Auth:JwtSigningKey"] = SigningKey },
            ambiente);

        headers.Should().NotContain(h => h.StartsWith("X-Debug", StringComparison.OrdinalIgnoreCase));
    }

    private static IList<string> CabecalhosPermitidos(Dictionary<string, string?> settings, string ambiente)
    {
        settings.TryAdd("Cors:AllowedOrigins:0", "https://app.exemplo.com");
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var services = new ServiceCollection();
        services.AddApiFoundation(configuration, new StubHostEnvironment { EnvironmentName = ambiente });

        using var provider = services.BuildServiceProvider();
        var policy = provider.GetRequiredService<IOptions<AspNetCorsOptions>>().Value.GetPolicy(ApiCorsOptions.PolicyName);
        return policy!.Headers;
    }

    private sealed class StubHostEnvironment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Production";
        public string ApplicationName { get; set; } = "ControleFinanceiro.Api.Tests";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = null!;
    }
}
