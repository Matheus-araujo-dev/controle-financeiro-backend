using System.Threading.RateLimiting;
using ControleFinanceiro.Api.Configuration;

namespace ControleFinanceiro.Api.Mcp;

/// <summary>
/// Conta cada <c>tools/call</c> do MCP por credencial (SEG-15): um lote JSON-RPC com dezenas
/// de chamadas valia 1 no rate limit da requisição.
/// </summary>
public sealed class McpLimiteChamadas : IDisposable
{
    private readonly PartitionedRateLimiter<string> _limitador;

    public McpLimiteChamadas()
        : this(RateLimitPolicies.ChamadasMcpPorMinuto)
    {
    }

    public McpLimiteChamadas(int chamadasPorMinuto)
    {
        _limitador = PartitionedRateLimiter.Create<string, string>(chave =>
            RateLimitPartition.GetFixedWindowLimiter(chave, _ => new FixedWindowRateLimiterOptions
            {
                AutoReplenishment = true,
                PermitLimit = chamadasPorMinuto,
                QueueLimit = 0,
                Window = TimeSpan.FromMinutes(1)
            }));
    }

    public bool TentarConsumir(string chave)
    {
        using var lease = _limitador.AttemptAcquire(chave);
        return lease.IsAcquired;
    }

    public void Dispose() => _limitador.Dispose();
}
