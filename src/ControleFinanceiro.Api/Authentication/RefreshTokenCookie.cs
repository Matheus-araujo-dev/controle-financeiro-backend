using ControleFinanceiro.Api.Configuration;
using Microsoft.Extensions.Options;

namespace ControleFinanceiro.Api.Authentication;

/// <summary>
/// Cookie HttpOnly do refresh token, igual em login, refresh, troca e criação de workspace
/// (LOG-32: as duas cópias divergiam no SameSite e a troca podia ser descartada pelo navegador).
/// A validade segue <c>Auth:RefreshTokenDays</c>.
/// </summary>
public sealed class RefreshTokenCookie(IWebHostEnvironment env, IOptions<AuthOptions> authOptions)
{
    public const string Nome = "refreshToken";
    public const string Caminho = "/api/v1/auth";

    public static string? Ler(HttpRequest request) => request.Cookies[Nome];

    public void Definir(HttpResponse response, string token) =>
        response.Cookies.Append(Nome, token, Opcoes(DateTimeOffset.UtcNow.AddDays(Math.Max(1, authOptions.Value.RefreshTokenDays))));

    public void Limpar(HttpResponse response) => response.Cookies.Delete(Nome, Opcoes(expira: null));

    private CookieOptions Opcoes(DateTimeOffset? expira) => new()
    {
        HttpOnly = true,
        Secure = env.IsProduction(),
        // Frontend e API em domínios diferentes: em produção o cookie precisa ser cross-site.
        SameSite = env.IsProduction() ? SameSiteMode.None : SameSiteMode.Strict,
        Expires = expira,
        Path = Caminho
    };

    /// <summary>
    /// Requisição de navegador vinda de origem fora do CORS (ex.: formulário de outro site
    /// postando em /auth/logout com o cookie SameSite=None) — SEG-37. Sem Origin (cliente
    /// não-navegador ou mesma origem), passa.
    /// </summary>
    public static bool OrigemCruzadaNaoPermitida(HttpRequest request, IConfiguration configuration)
    {
        var origem = request.Headers.Origin.ToString();
        if (string.IsNullOrWhiteSpace(origem))
            return false;

        var permitidas = configuration.GetSection(CorsOptions.SectionName).Get<CorsOptions>()?.AllowedOrigins
            ?? new CorsOptions().AllowedOrigins;
        return !permitidas.Any(p => string.Equals(p.Trim().TrimEnd('/'), origem.TrimEnd('/'), StringComparison.OrdinalIgnoreCase));
    }
}
