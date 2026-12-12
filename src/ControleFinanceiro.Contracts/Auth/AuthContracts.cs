using System.ComponentModel.DataAnnotations;

namespace ControleFinanceiro.Contracts.Auth;

/// <param name="Nonce">
/// Valor gerado pelo frontend e enviado ao Google na URL de autorização. Quando
/// informado, precisa ser igual à claim <c>nonce</c> do id_token.
/// </param>
public sealed record GoogleLoginRequest([Required][StringLength(8192)] string IdToken, [StringLength(256)] string? Nonce = null);

public sealed record RefreshTokenRequest(string? RefreshToken);

public sealed record LogoutRequest(string? RefreshToken);

public sealed record WorkspaceResumoResponse(
    Guid Id,
    string Nome,
    string Papel);

public sealed record FamiliaResumoResponse(
    Guid Id,
    string Nome,
    string Papel);

public sealed record UsuarioAutenticadoResponse(
    Guid Id,
    string Email,
    string Nome,
    string? AvatarUrl,
    WorkspaceResumoResponse Workspace,
    FamiliaResumoResponse Familia);

public sealed record AuthTokenResponse(
    string AccessToken,
    DateTime ExpiresAtUtc,
    string RefreshToken,
    UsuarioAutenticadoResponse Usuario);
