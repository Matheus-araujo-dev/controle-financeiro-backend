using System.Security.Claims;
using ControleFinanceiro.SharedKernel.Abstractions;
using Microsoft.AspNetCore.Http;

namespace ControleFinanceiro.Infrastructure.Identity;

public sealed class HttpCurrentUser(IHttpContextAccessor httpContextAccessor) : ICurrentUser
{
    public bool IsAuthenticated =>
        httpContextAccessor.HttpContext?.User?.Identity?.IsAuthenticated ?? false;

    public string? UserId
    {
        get
        {
            var user = AuthenticatedUser();

            return user?.FindFirstValue(ClaimTypes.NameIdentifier)
                ?? user?.FindFirstValue("sub")
                ?? user?.FindFirstValue(ClaimTypes.Name)
                ?? user?.Identity?.Name;
        }
    }

    public string? UserEmail =>
        AuthenticatedUser()?.FindFirstValue(System.IdentityModel.Tokens.Jwt.JwtRegisteredClaimNames.Email)
        ?? AuthenticatedUser()?.FindFirstValue(ClaimTypes.Email);

    public Guid? WorkspaceId
    {
        get
        {
            var claim = AuthenticatedUser()?.FindFirstValue(JwtTokenService.WorkspaceClaim)
                ?? AuthenticatedUser()?.FindFirstValue(JwtTokenService.FamiliaClaim);

            return Guid.TryParse(claim, out var workspaceId) ? workspaceId : null;
        }
    }

    public Guid? FamiliaId => WorkspaceId;

    public string? Papel => AuthenticatedUser()?.FindFirstValue(JwtTokenService.PapelClaim);

    public bool AutenticadoPorApiKey =>
        string.Equals(AuthenticatedUser()?.FindFirstValue("auth_method"), "api_key", StringComparison.OrdinalIgnoreCase);

    public string? EscopoApiKey =>
        AutenticadoPorApiKey ? AuthenticatedUser()?.FindFirstValue("api_key_scope") : null;

    public Guid? SessaoId =>
        Guid.TryParse(AuthenticatedUser()?.FindFirstValue(JwtTokenService.SessaoClaim), out var sessaoId) ? sessaoId : null;

    public string? CanalRequisicao =>
        httpContextAccessor.HttpContext is { } contexto
            ? ControleFinanceiro.SharedKernel.Common.OrigemAuditoria.DaRequisicao(
                contexto.Request.Path.Value ?? string.Empty, IsAuthenticated, AutenticadoPorApiKey)
            : null;

    private ClaimsPrincipal? AuthenticatedUser()
    {
        var user = httpContextAccessor.HttpContext?.User;
        return user?.Identity?.IsAuthenticated == true ? user : null;
    }
}
