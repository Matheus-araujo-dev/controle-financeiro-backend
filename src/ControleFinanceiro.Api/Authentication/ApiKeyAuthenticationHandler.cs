using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Domain.Identidade;
using ControleFinanceiro.Infrastructure.Identity;
using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace ControleFinanceiro.Api.Authentication;

public sealed class ApiKeyAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder,
    IServiceScopeFactory scopeFactory)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "ApiKey";
    public const string HeaderName = "X-Api-Key";

    /// <summary>Id da chave usada na requisição (o "sub" é o do membro dono, quando houver).</summary>
    public const string ApiKeyIdClaim = "api_key_id";
    // Nome da própria chave (ClaimTypes.Name traz o nome do dono quando a chave é de um membro).
    public const string ApiKeyNomeClaim = "api_key_name";

    /// <summary>Prefixo das chaves geradas pelo sistema (permite enviá-las como Bearer, padrão de clientes MCP).</summary>
    public const string PrefixoChave = "cfk_";

    private const string PrefixoBearer = "Bearer ";

    /// <summary>
    /// Extrai a API key do header X-Api-Key ou de "Authorization: Bearer cfk_…".
    /// Tokens Bearer sem o prefixo das chaves continuam sendo tratados como JWT.
    /// </summary>
    public static bool TentarObterChave(HttpRequest request, out string chave)
    {
        if (request.Headers.TryGetValue(HeaderName, out var headerValue) && !string.IsNullOrWhiteSpace(headerValue))
        {
            chave = headerValue.ToString().Trim();
            return true;
        }

        var autorizacao = request.Headers.Authorization.ToString();
        if (autorizacao.StartsWith(PrefixoBearer, StringComparison.OrdinalIgnoreCase)
            && autorizacao[PrefixoBearer.Length..].Trim() is { } token
            && token.StartsWith(PrefixoChave, StringComparison.Ordinal))
        {
            chave = token;
            return true;
        }

        chave = string.Empty;
        return false;
    }

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!TentarObterChave(Request, out var rawKey))
        {
            return AuthenticateResult.NoResult();
        }

        if (rawKey.Length < 32)
        {
            return AuthenticateResult.Fail("API key format is invalid.");
        }

        var keyHash = HashKey(rawKey);

        // Usar scope dedicado para evitar conflitos de lifetime com o DbContext do request
        await using var scope = scopeFactory.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<IAppDbContext>();

        var apiKey = await dbContext.ApiKeys
            .AsNoTracking()
            .FirstOrDefaultAsync(k => k.KeyHash == keyHash, Context.RequestAborted);

        if (apiKey is null)
        {
            return AuthenticateResult.Fail("Invalid API key.");
        }

        var agora = DateTime.UtcNow;
        if (!apiKey.EstaValida(agora))
        {
            return AuthenticateResult.Fail("API key is expired or revoked.");
        }

        // Família desativada (excluída, aguardando o expurgo): nenhuma chave dela vale.
        if (await dbContext.Familias.AsNoTracking().AnyAsync(f => f.Id == apiKey.FamiliaId && !f.Ativa, Context.RequestAborted))
        {
            return AuthenticateResult.Fail("API key is expired or revoked.");
        }

        // Chave ligada a um membro: age como essa pessoa, com o papel ATUAL dela na família
        // (resolvido a cada requisição). Quem saiu da família perde o acesso pela chave também.
        var sujeito = apiKey.Id.ToString();
        var nome = apiKey.Nome;
        var papel = apiKey.Papel;
        if (apiKey.UsuarioId is { } usuarioId)
        {
            var membro = await dbContext.MembrosFamilia.AsNoTracking()
                .Where(m => m.FamiliaId == apiKey.FamiliaId && m.UsuarioId == usuarioId)
                .Select(m => new { m.Papel, Nome = m.Usuario != null ? m.Usuario.Nome : null })
                .FirstOrDefaultAsync(Context.RequestAborted);

            if (membro is null)
            {
                return AuthenticateResult.Fail("API key owner is no longer a member of the family.");
            }

            sujeito = usuarioId.ToString();
            nome = string.IsNullOrWhiteSpace(membro.Nome) ? apiKey.Nome : membro.Nome;
            papel = membro.Papel.ToString();
        }

        await RegistrarUsoAsync(dbContext, apiKey, agora);

        var claims = new[]
        {
            new Claim(ClaimTypes.NameIdentifier, sujeito),
            new Claim("sub", sujeito),
            new Claim(ClaimTypes.Name, nome),
            new Claim(JwtTokenService.WorkspaceClaim, apiKey.FamiliaId.ToString()),
            new Claim(JwtTokenService.FamiliaClaim, apiKey.FamiliaId.ToString()),
            new Claim(JwtTokenService.PapelClaim, papel),
            new Claim("auth_method", "api_key"),
            new Claim("api_key_scope", apiKey.Escopo),
            new Claim(ApiKeyNomeClaim, apiKey.Nome),
            new Claim(ApiKeyIdClaim, apiKey.Id.ToString())
        };

        var identity = new ClaimsIdentity(claims, Scheme.Name);
        var principal = new ClaimsPrincipal(identity);
        var ticket = new AuthenticationTicket(principal, Scheme.Name);

        return AuthenticateResult.Success(ticket);
    }

    /// <summary>Intervalo mínimo entre duas gravações de "último uso" da mesma chave (SEG-37).</summary>
    public static readonly TimeSpan IntervaloRegistroUso = TimeSpan.FromMinutes(1);

    /// <summary>
    /// Grava o último uso no máximo uma vez por minuto por chave, numa única instrução
    /// condicional (requisições simultâneas não gravam duas vezes). Falha aqui não
    /// impede a autenticação, mas fica no log.
    /// </summary>
    private async Task RegistrarUsoAsync(IAppDbContext dbContext, ApiKey apiKey, DateTime agora)
    {
        var limite = agora - IntervaloRegistroUso;
        if (apiKey.UltimoUsoEmUtc is { } ultimo && ultimo > limite)
        {
            return;
        }

        try
        {
            await dbContext.ApiKeys
                .Where(k => k.Id == apiKey.Id && (k.UltimoUsoEmUtc == null || k.UltimoUsoEmUtc <= limite))
                .ExecuteUpdateAsync(s => s.SetProperty(k => k.UltimoUsoEmUtc, agora), Context.RequestAborted);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Logger.LogWarning(ex, "Falha ao registrar o último uso da API key {ApiKeyId}.", apiKey.Id);
        }
    }

    internal static string HashKey(string key)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(key));
        return Convert.ToHexString(hash);
    }
}