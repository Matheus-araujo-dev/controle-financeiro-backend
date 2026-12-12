using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Contracts.Auth;
using ControleFinanceiro.Domain.Identidade;
using ControleFinanceiro.SharedKernel.Abstractions;

namespace ControleFinanceiro.Application.Identidade;

/// <summary>
/// Emite a sessão (access token + refresh token) para um usuário numa família — usado pelo login,
/// pelo refresh e pela troca/criação de família (CC-08: antes havia uma cópia em cada serviço).
/// </summary>
public sealed class SessaoEmissor(IAppDbContext dbContext, ITokenService tokenService, IClock clock)
{
    public async Task<AuthTokenResponse> EmitirAsync(
        Usuario usuario,
        Familia familia,
        PapelFamilia papel,
        CancellationToken cancellationToken,
        bool persistir = true)
    {
        var accessToken = tokenService.CreateAccessToken(usuario, familia.Id, papel);
        var refreshTokenValue = tokenService.GenerateOpaqueToken();

        dbContext.RefreshTokens.Add(RefreshToken.Criar(
            usuario.Id,
            tokenService.HashToken(refreshTokenValue),
            clock.UtcNow.Add(tokenService.RefreshTokenLifetime)));

        if (persistir)
        {
            await dbContext.SaveChangesAsync(cancellationToken);
        }

        return new AuthTokenResponse(
            accessToken.AccessToken,
            accessToken.ExpiresAtUtc,
            refreshTokenValue,
            new UsuarioAutenticadoResponse(
                usuario.Id,
                usuario.Email,
                usuario.Nome,
                usuario.AvatarUrl,
                new WorkspaceResumoResponse(familia.Id, familia.Nome, papel.ToString()),
                new FamiliaResumoResponse(familia.Id, familia.Nome, papel.ToString())));
    }
}
