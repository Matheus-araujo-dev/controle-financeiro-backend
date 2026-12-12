using ControleFinanceiro.Domain.Identidade;

namespace ControleFinanceiro.Application.Identidade;

public sealed record AccessTokenResult(string AccessToken, DateTime ExpiresAtUtc);

public interface ITokenService
{
    AccessTokenResult CreateAccessToken(Usuario usuario, Guid familiaId, PapelFamilia papel);

    /// <summary>
    /// Access token ligado à sessão (o refresh token emitido junto): a claim <c>sid</c>
    /// permite revogar a sessão corrente na troca de workspace sem ler o cookie (SEG-25).
    /// </summary>
    AccessTokenResult CreateAccessToken(Usuario usuario, Guid familiaId, PapelFamilia papel, Guid sessaoId) =>
        CreateAccessToken(usuario, familiaId, papel);

    string GenerateOpaqueToken();

    string HashToken(string token);

    TimeSpan RefreshTokenLifetime { get; }
}
