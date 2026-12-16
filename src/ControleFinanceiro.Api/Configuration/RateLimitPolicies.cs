using System.Threading.RateLimiting;

namespace ControleFinanceiro.Api.Configuration;

public static class RateLimitPolicies
{
    public const string StrictPolicy = "Strict";
    public const string StandardPolicy = "Standard";
    public const string RelaxedPolicy = "Relaxed";

    /// <summary>30 mensagens por minuto para endpoints de IA (custo de API).</summary>
    public const string AiPolicy = "Ai";

    /// <summary>Uploads com parsing pesado (PDF/OCR de fatura, extrato): 10 por minuto (SEG-29).</summary>
    public const string UploadPolicy = "Upload";

    /// <summary>Requisições ao servidor MCP; cada tools/call ainda conta em <see cref="ChamadasMcpPorMinuto"/> (SEG-15).</summary>
    public const string McpPolicy = "Mcp";

    /// <summary>Login (<c>POST /auth/google</c>): 10 por minuto por IP, só para o login, para que refresh e logout não consumam a cota.</summary>
    public const string LoginPolicy = "Login";

    /// <summary>Refresh e logout: 30 por minuto por IP. Vários usuários atrás do mesmo IP (casa, NAT) e várias abas não esgotam a cota.</summary>
    public const string SessaoPolicy = "Sessao";

    /// <summary>Chamadas de ferramenta via MCP por credencial e minuto, somando todos os lotes.</summary>
    public const int ChamadasMcpPorMinuto = 60;

    public static readonly Dictionary<string, FixedWindowRateLimiterOptions> Policies = new()
    {
        [StrictPolicy] = new()
        {
            AutoReplenishment = true,
            PermitLimit = 5,
            QueueLimit = 0,
            Window = TimeSpan.FromMinutes(1)
        },
        [StandardPolicy] = new()
        {
            AutoReplenishment = true,
            PermitLimit = 100,
            QueueLimit = 0,
            Window = TimeSpan.FromMinutes(1)
        },
        [RelaxedPolicy] = new()
        {
            AutoReplenishment = true,
            PermitLimit = 500,
            QueueLimit = 0,
            Window = TimeSpan.FromMinutes(1)
        },
        [AiPolicy] = new()
        {
            AutoReplenishment = true,
            PermitLimit = 30,
            QueueLimit = 0,
            Window = TimeSpan.FromMinutes(1)
        },
        [UploadPolicy] = new()
        {
            AutoReplenishment = true,
            PermitLimit = 10,
            QueueLimit = 0,
            Window = TimeSpan.FromMinutes(1)
        },
        [LoginPolicy] = new()
        {
            AutoReplenishment = true,
            PermitLimit = 10,
            QueueLimit = 0,
            Window = TimeSpan.FromMinutes(1)
        },
        [SessaoPolicy] = new()
        {
            AutoReplenishment = true,
            PermitLimit = 30,
            QueueLimit = 0,
            Window = TimeSpan.FromMinutes(1)
        },
        [McpPolicy] = new()
        {
            AutoReplenishment = true,
            PermitLimit = 60,
            QueueLimit = 0,
            Window = TimeSpan.FromMinutes(1)
        }
    };

    /// <summary>
    /// Limite global (todas as rotas, além da política do endpoint): sem ele, controllers
    /// sem <c>[EnableRateLimiting]</c> não tinham freio algum (SEG-29).
    /// </summary>
    public const string GlobalPolicy = RelaxedPolicy;

    public const string DefaultPolicy = StandardPolicy;
}