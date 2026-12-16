using ControleFinanceiro.Api.Authentication;
using ControleFinanceiro.Api.Configuration;
using ControleFinanceiro.Application.Identidade;
using ControleFinanceiro.Contracts.Auth;
using ControleFinanceiro.Contracts.Errors;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace ControleFinanceiro.Api.Controllers;

[ApiController]
[ControleFinanceiro.Api.Filters.PermiteVisualizador]
// Login e sessão têm cotas separadas: refreshes de várias abas ou de outro usuário no
// mesmo IP não podem bloquear o login (429 no primeiro login).
[Route("api/v1/auth")]
public sealed class AuthController(
    AuthAppService authAppService,
    RefreshTokenCookie refreshTokenCookie,
    IConfiguration configuration) : ControllerBase
{
    [AllowAnonymous]
    [HttpPost("google")]
    [EnableRateLimiting(RateLimitPolicies.LoginPolicy)]
    [ProducesResponseType(typeof(AuthTokenResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<AuthTokenResponse>> LoginComGoogle(
        [FromBody] GoogleLoginRequest request,
        CancellationToken cancellationToken)
    {
        var response = await authAppService.LoginComGoogleAsync(request.IdToken, request.Nonce, cancellationToken);
        refreshTokenCookie.Definir(Response, response.RefreshToken);
        return Ok(response with { RefreshToken = string.Empty });
    }

    [AllowAnonymous]
    [HttpPost("refresh")]
    [EnableRateLimiting(RateLimitPolicies.SessaoPolicy)]
    [ProducesResponseType(typeof(AuthTokenResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<AuthTokenResponse>> Refresh(CancellationToken cancellationToken)
    {
        var token = RefreshTokenCookie.Ler(Request) ?? string.Empty;
        var response = await authAppService.RefreshAsync(token, cancellationToken);
        refreshTokenCookie.Definir(Response, response.RefreshToken);
        return Ok(response with { RefreshToken = string.Empty });
    }

    [AllowAnonymous]
    [HttpPost("logout")]
    [EnableRateLimiting(RateLimitPolicies.SessaoPolicy)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> Logout(CancellationToken cancellationToken)
    {
        // Logout é anônimo e o cookie é SameSite=None em produção: um formulário de outro
        // site derrubaria a sessão do usuário (SEG-37).
        if (RefreshTokenCookie.OrigemCruzadaNaoPermitida(Request, configuration))
        {
            return StatusCode(StatusCodes.Status403Forbidden);
        }

        await authAppService.LogoutAsync(RefreshTokenCookie.Ler(Request), cancellationToken);
        refreshTokenCookie.Limpar(Response);
        return NoContent();
    }
}
