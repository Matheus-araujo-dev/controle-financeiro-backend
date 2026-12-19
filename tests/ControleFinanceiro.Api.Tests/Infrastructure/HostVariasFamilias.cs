using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using ControleFinanceiro.Application.Common.Exceptions;
using ControleFinanceiro.Application.Identidade;
using ControleFinanceiro.Contracts.Auth;
using ControleFinanceiro.Contracts.Familias;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace ControleFinanceiro.Api.Tests.Infrastructure;

/// <summary>
/// Host com login real (SelfJwt): cada nome vira um usuário com a própria família, e
/// <see cref="EntrarNaFamiliaAsync"/> coloca um segundo usuário na família de outro pelo fluxo de
/// convite. Serve aos testes de papel e de isolamento entre famílias.
/// </summary>
internal sealed class HostVariasFamilias : IAsyncDisposable
{
    private const string SigningKey = "chave-de-teste-para-jwt-com-tamanho-suficiente-123456";

    private readonly CustomWebApplicationFactory _factory = new();
    private WebApplicationFactory<Program> _selfJwt = null!;

    public IServiceProvider Services => _selfJwt.Services;

    public static async Task<HostVariasFamilias> CriarAsync(Action<IServiceCollection>? configurar = null, IReadOnlyDictionary<string, string>? configuracoes = null)
    {
        var host = new HostVariasFamilias();
        await host._factory.InitializeAsync();
        host._selfJwt = host._factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Auth:Mode", "SelfJwt");
            builder.UseSetting("Auth:JwtSigningKey", SigningKey);
            builder.UseSetting("Auth:GoogleClientId", "test-client-id");
            foreach (var (chave, valor) in configuracoes ?? new Dictionary<string, string>())
                builder.UseSetting(chave, valor);
            builder.ConfigureServices(services =>
            {
                services.AddScoped<IGoogleTokenValidator, ValidadorGoogleDeTeste>();
                configurar?.Invoke(services);
            });
        });
        return host;
    }

    /// <summary>Login do usuário <paramref name="nome"/> (e-mail <c>nome@example.com</c>).</summary>
    public async Task<(HttpClient Cliente, AuthTokenResponse Sessao)> EntrarAsync(string nome)
    {
        using var anonimo = _selfJwt.CreateClient();
        var resposta = await anonimo.PostAsJsonAsync("/api/v1/auth/google", new GoogleLoginRequest($"token-{nome}"));
        resposta.StatusCode.Should().Be(HttpStatusCode.OK, await resposta.Content.ReadAsStringAsync());
        var sessao = (await resposta.Content.ReadFromJsonAsync<AuthTokenResponse>())!;
        return (ClienteCom(sessao.AccessToken), sessao);
    }

    /// <summary>
    /// O administrador convida <paramref name="nome"/> com o papel dado; o convidado aceita e
    /// seleciona a família. Devolve o cliente já no workspace do administrador.
    /// </summary>
    public async Task<(HttpClient Cliente, AuthTokenResponse Sessao)> EntrarNaFamiliaAsync(
        HttpClient administrador, Guid familiaId, string nome, string papel)
    {
        var convite = await administrador.PostAsJsonAsync("/api/v1/familias/convites",
            new CriarConviteFamiliaRequest($"{nome}@example.com", papel));
        convite.StatusCode.Should().Be(HttpStatusCode.Created, await convite.Content.ReadAsStringAsync());
        var token = (await convite.Content.ReadFromJsonAsync<ConviteCriadoResponse>())!.Token;

        var (cliente, _) = await EntrarAsync(nome);
        var aceite = await cliente.PostAsync($"/api/v1/familias/convites/{token}/aceitar", null);
        aceite.StatusCode.Should().Be(HttpStatusCode.OK, await aceite.Content.ReadAsStringAsync());

        var selecao = await cliente.PostAsync($"/api/v1/familias/{familiaId}/selecionar", null);
        selecao.StatusCode.Should().Be(HttpStatusCode.OK, await selecao.Content.ReadAsStringAsync());
        var sessao = (await selecao.Content.ReadFromJsonAsync<SelecionarFamiliaResponse>())!.Sessao;
        cliente.Dispose();
        return (ClienteCom(sessao.AccessToken), sessao);
    }

    public HttpClient ClienteCom(string accessToken)
    {
        var cliente = _selfJwt.CreateClient();
        cliente.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        return cliente;
    }

    public HttpClient ClienteAnonimo() => _selfJwt.CreateClient();

    public async ValueTask DisposeAsync()
    {
        await _selfJwt.DisposeAsync();
        await _factory.DisposeAsync();
    }

    private sealed class ValidadorGoogleDeTeste : IGoogleTokenValidator
    {
        public Task<GoogleUserInfo> ValidateAsync(string idToken, CancellationToken cancellationToken)
        {
            if (!idToken.StartsWith("token-", StringComparison.Ordinal) || idToken.Length <= 6)
            {
                throw new AuthenticationFailedException("Token Google inválido.");
            }

            // "token-antigo-nome": mesma conta, mas emitido há 55 minutos (reautenticação vencida).
            var nome = idToken[6..];
            DateTime? expira = null;
            if (nome.StartsWith("antigo-", StringComparison.Ordinal))
            {
                nome = nome[7..];
                expira = DateTime.UtcNow.AddMinutes(5);
            }

            // "token-recriada-nome": outra conta Google (subject novo) com o mesmo e-mail.
            var subject = $"google-sub-{nome}";
            if (nome.StartsWith("recriada-", StringComparison.Ordinal))
            {
                nome = nome[9..];
            }

            return Task.FromResult(new GoogleUserInfo(
                subject, $"{nome}@example.com", nome, null, ExpiraEmUtc: expira));
        }
    }
}
