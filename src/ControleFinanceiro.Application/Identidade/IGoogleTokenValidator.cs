namespace ControleFinanceiro.Application.Identidade;

/// <summary>Dados do id_token do Google já validado (assinatura, emissor, audiência e validade).</summary>
/// <param name="EmailVerificado">Claim <c>email_verified</c>: só e-mail verificado identifica a pessoa (SEG-22).</param>
/// <param name="Nonce">Claim <c>nonce</c> enviada pelo frontend na URL de autorização (SEG-03 do frontend).</param>
/// <param name="ExpiraEmUtc">Expiração do id_token (claim <c>exp</c>).</param>
public sealed record GoogleUserInfo(
    string Subject,
    string Email,
    string Nome,
    string? AvatarUrl,
    bool EmailVerificado = true,
    string? Nonce = null,
    DateTime? ExpiraEmUtc = null);

public interface IGoogleTokenValidator
{
    Task<GoogleUserInfo> ValidateAsync(string idToken, CancellationToken cancellationToken);
}

/// <summary>
/// Registro de valores de uso único (ex.: o <c>nonce</c> do login Google): o primeiro
/// registro vale, os seguintes são recusados até a expiração informada.
/// </summary>
public interface IRegistroUsoUnico
{
    /// <returns>true se o valor ainda não tinha sido usado.</returns>
    bool TentarRegistrar(string escopo, string valor, DateTime expiraEmUtc);
}
