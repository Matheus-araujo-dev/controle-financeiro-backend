using ControleFinanceiro.Api.Authentication;
using ControleFinanceiro.Api.Configuration;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Contracts.Errors;
using System.Security.Claims;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Mvc;
using Microsoft.IdentityModel.Tokens;

namespace ControleFinanceiro.Api.Extensions;

public static class AuthenticationServiceCollectionExtensions
{
    public static IServiceCollection AddApiFoundation(
        this IServiceCollection services,
        IConfiguration configuration,
        IHostEnvironment environment)
    {
        services.ConfigureApiBehavior();
        services.AddApiCors(configuration, environment);
        services.AddApiAuthentication(configuration, environment);
        return services;
    }

    private static IServiceCollection AddApiCors(
        this IServiceCollection services,
        IConfiguration configuration,
        IHostEnvironment environment)
    {
        // Lido direto da configuração: o objeto de opções já nasce com as origens localhost
        // e esconderia um deploy sem CORS configurado.
        var configuradas = configuration.GetSection($"{CorsOptions.SectionName}:{nameof(CorsOptions.AllowedOrigins)}").Get<string[]>() ?? [];
        var allowedOrigins = configuradas
            .Where(origin => !string.IsNullOrWhiteSpace(origin))
            .Select(origin => origin.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (allowedOrigins.Length == 0)
        {
            // Fora de desenvolvimento, cair nas origens localhost com credenciais esconderia
            // um deploy sem CORS configurado (SEG-37).
            if (!environment.IsDevelopment() && !environment.IsEnvironment("Testing"))
            {
                throw new InvalidOperationException(
                    "Cors:AllowedOrigins deve estar configurado fora de Development (ex.: Cors__AllowedOrigins__0=https://app.exemplo.com).");
            }

            allowedOrigins = new CorsOptions().AllowedOrigins;
        }

        var allowedHeaders = new List<string> { "Authorization", "Content-Type", "X-Correlation-ID", "Accept", "Origin", "X-Api-Key" };

        // Cabeçalhos do modo de autenticação Development (usuário e papel simulados):
        // só entram na política quando esse modo está ativo em ambiente de desenvolvimento.
        var authOptions = configuration.GetSection(AuthOptions.SectionName).Get<AuthOptions>() ?? new AuthOptions();
        if (string.Equals(authOptions.Mode, AuthOptions.DevelopmentMode, StringComparison.OrdinalIgnoreCase)
            && (environment.IsDevelopment() || environment.IsEnvironment("Testing")))
        {
            allowedHeaders.Add(authOptions.DevelopmentUserHeader);
            allowedHeaders.Add(DevelopmentAuthenticationHandler.PapelHeader);
        }

        services.AddCors(options =>
        {
            options.AddPolicy(CorsOptions.PolicyName, policy =>
            {
                policy.WithOrigins(allowedOrigins)
                    .WithHeaders([.. allowedHeaders])
                    .WithMethods("GET", "POST", "PUT", "PATCH", "DELETE", "OPTIONS")
                    // Downloads (anexos, documento original da importação) levam o nome do arquivo
                    // neste cabeçalho; sem expô-lo, o navegador o esconde do frontend em outro domínio.
                    .WithExposedHeaders("Content-Disposition", "X-Operacao-Id")
                    .AllowCredentials();
            });
        });

        return services;
    }

    private static IServiceCollection AddApiAuthentication(
        this IServiceCollection services,
        IConfiguration configuration,
        IHostEnvironment environment)
    {
        var authOptions = configuration.GetSection(AuthOptions.SectionName).Get<AuthOptions>() ?? new AuthOptions();
        var useJwtBearer = string.Equals(authOptions.Mode, AuthOptions.JwtBearerMode, StringComparison.OrdinalIgnoreCase);
        var useSelfJwt = string.Equals(authOptions.Mode, AuthOptions.SelfJwtMode, StringComparison.OrdinalIgnoreCase);
        var useDevelopment = string.Equals(authOptions.Mode, AuthOptions.DevelopmentMode, StringComparison.OrdinalIgnoreCase);

        if (!useJwtBearer && !useSelfJwt && !useDevelopment)
        {
            throw new InvalidOperationException(
                $"Auth:Mode invalido: '{authOptions.Mode}'. Valores permitidos: " +
                $"'{AuthOptions.JwtBearerMode}', '{AuthOptions.SelfJwtMode}', '{AuthOptions.DevelopmentMode}'.");
        }

        if (useDevelopment && !environment.IsDevelopment() && !environment.IsEnvironment("Testing"))
        {
            throw new InvalidOperationException(
                $"Auth:Mode='{AuthOptions.DevelopmentMode}' e proibido no ambiente '{environment.EnvironmentName}'. " +
                "Use 'SelfJwt' ou 'JwtBearer' em producao.");
        }

        var primaryScheme = useJwtBearer || useSelfJwt
            ? JwtBearerDefaults.AuthenticationScheme
            : DevelopmentAuthenticationHandler.SchemeName;

        var authenticationBuilder = services.AddAuthentication(options =>
        {
            options.DefaultScheme = "AutoSelect";
            options.DefaultChallengeScheme = primaryScheme;
        })
        .AddPolicyScheme("AutoSelect", "Auto-select API Key or JWT", options =>
        {
            options.ForwardDefaultSelector = context =>
            {
                if (ApiKeyAuthenticationHandler.TentarObterChave(context.Request, out _))
                    return ApiKeyAuthenticationHandler.SchemeName;
                return primaryScheme;
            };
        });

        if (useSelfJwt)
        {
            if (string.IsNullOrWhiteSpace(authOptions.JwtSigningKey)
                || authOptions.JwtSigningKey.Contains("${", StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    "Auth:JwtSigningKey deve estar configurada quando o modo de autenticacao e SelfJwt.");
            }

            if (Encoding.UTF8.GetByteCount(authOptions.JwtSigningKey) < 32)
            {
                throw new InvalidOperationException(
                    "Auth:JwtSigningKey deve ter pelo menos 32 bytes para assinar tokens JWT.");
            }

            authenticationBuilder.AddJwtBearer(options =>
            {
                options.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuer = true,
                    ValidIssuer = authOptions.JwtIssuer,
                    ValidateAudience = true,
                    ValidAudience = authOptions.JwtAudience,
                    ValidateIssuerSigningKey = true,
                    IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(authOptions.JwtSigningKey)),
                    ValidateLifetime = true,
                    ClockSkew = TimeSpan.FromMinutes(1)
                };
                // Usuário desativado (ex.: pediu o esquecimento LGPD), removido da família ou com
                // papel alterado perde o acesso na hora, não só quando o access token expira.
                options.Events = new JwtBearerEvents { OnTokenValidated = RecusarSessaoDesatualizadaAsync };
            });
        }
        else if (useJwtBearer)
        {
            authenticationBuilder.AddJwtBearer(options =>
            {
                options.Authority = authOptions.Authority;
                options.Audience = authOptions.Audience;
                options.RequireHttpsMetadata = authOptions.RequireHttpsMetadata;
            });
        }
        else
        {
            authenticationBuilder.AddScheme<AuthenticationSchemeOptions, DevelopmentAuthenticationHandler>(
                DevelopmentAuthenticationHandler.SchemeName,
                _ => { });
        }

        authenticationBuilder.AddScheme<AuthenticationSchemeOptions, ApiKeyAuthenticationHandler>(
            ApiKeyAuthenticationHandler.SchemeName,
            _ => { });

        return services;
    }

    /// <summary>
    /// Depois de trocado por um novo (refresh), o refresh token antigo continua aceito como sessão
    /// do access token por este tempo: cobre as requisições que já estavam em voo com o token antigo.
    /// </summary>
    private static readonly TimeSpan ToleranciaAposRotacao = TimeSpan.FromMinutes(1);

    /// <summary>
    /// Confere no banco, a cada requisição, o que o JWT afirma: usuário ativo, participação
    /// no workspace com o mesmo papel (SEG-21) e sessão não revogada (R2-BE-30). Papel e família
    /// ficavam congelados por até 30 minutos depois de o administrador remover ou rebaixar alguém;
    /// com a recusa, o frontend renova a sessão e recebe o papel atual (ou é deslogado, se saiu da
    /// família). A claim <c>sid</c> aponta para o refresh token da sessão: logout, detecção de reuso
    /// e troca de workspace revogam esse registro, e o access token deixa de valer na hora.
    /// Tudo em uma única consulta (R2-BE-10).
    /// </summary>
    private static async Task RecusarSessaoDesatualizadaAsync(TokenValidatedContext context)
    {
        var sub = context.Principal?.FindFirst(ClaimTypes.NameIdentifier)?.Value
            ?? context.Principal?.FindFirst("sub")?.Value;

        if (!Guid.TryParse(sub, out var usuarioId))
        {
            context.Fail("Token sem usuário válido.");
            return;
        }

        var workspaceClaim = context.Principal?.FindFirst(Infrastructure.Identity.JwtTokenService.WorkspaceClaim)?.Value
            ?? context.Principal?.FindFirst(Infrastructure.Identity.JwtTokenService.FamiliaClaim)?.Value;
        var temWorkspace = Guid.TryParse(workspaceClaim, out var workspaceId);
        var temSessao = Guid.TryParse(
            context.Principal?.FindFirst(Infrastructure.Identity.JwtTokenService.SessaoClaim)?.Value, out var sessaoId);

        // Escopo próprio: o AppDbContext fixa o tenant ao ser criado, e aqui o usuário da
        // requisição ainda não está autenticado. Resolver o do request o deixaria sem família.
        await using var scope = context.HttpContext.RequestServices
            .GetRequiredService<IServiceScopeFactory>().CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
        var estado = await db.Usuarios.AsNoTracking()
            .Where(u => u.Id == usuarioId)
            .Select(u => new
            {
                u.Ativo,
                Papel = db.MembrosFamilia
                    .Where(m => m.UsuarioId == usuarioId
                        && m.FamiliaId == workspaceId
                        && db.Familias.Any(f => f.Id == workspaceId && f.Ativa))
                    .Select(m => (Domain.Identidade.PapelFamilia?)m.Papel)
                    .FirstOrDefault(),
                Sessao = db.RefreshTokens
                    .Where(t => t.Id == sessaoId && t.UsuarioId == usuarioId)
                    .Select(t => new { t.RevogadoEmUtc, t.SubstituidoPorTokenHash })
                    .FirstOrDefault()
            })
            .FirstOrDefaultAsync(context.HttpContext.RequestAborted);

        if (estado is null || !estado.Ativo)
        {
            context.Fail("Usuário desativado.");
            return;
        }

        if (temSessao)
        {
            var agora = scope.ServiceProvider.GetRequiredService<SharedKernel.Abstractions.IClock>().UtcNow;
            var revogadaEm = estado.Sessao?.RevogadoEmUtc;
            var emRotacao = estado.Sessao?.SubstituidoPorTokenHash is not null
                && revogadaEm.HasValue && agora - revogadaEm.Value <= ToleranciaAposRotacao;
            if (estado.Sessao is null || (revogadaEm.HasValue && !emRotacao))
            {
                context.Fail("Sessão encerrada.");
                return;
            }
        }

        if (!temWorkspace)
        {
            return;
        }

        if (estado.Papel is null)
        {
            context.Fail("Participação no workspace encerrada.");
            return;
        }

        var papelClaim = context.Principal?.FindFirst(Infrastructure.Identity.JwtTokenService.PapelClaim)?.Value;
        if (!string.Equals(papelClaim, estado.Papel.Value.ToString(), StringComparison.OrdinalIgnoreCase))
        {
            context.Fail("Papel no workspace alterado.");
        }
    }

    private static IServiceCollection ConfigureApiBehavior(this IServiceCollection services)
    {
        services.PostConfigure<ApiBehaviorOptions>(options =>
        {
            options.InvalidModelStateResponseFactory = context =>
            {
                var errors = context.ModelState
                    .Where(entry => entry.Value?.Errors.Count > 0)
                    .ToDictionary(
                        entry => entry.Key,
                        entry => entry.Value!.Errors
                            .Select(error => string.IsNullOrWhiteSpace(error.ErrorMessage)
                                ? "The supplied value is invalid."
                                : error.ErrorMessage)
                            .ToArray());

                var response = new ApiErrorResponse(
                    "VALIDATION_ERROR",
                    "One or more fields are invalid.",
                    errors,
                    context.HttpContext.TraceIdentifier);

                return new BadRequestObjectResult(response);
            };
        });

        return services;
    }
}