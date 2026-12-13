using ControleFinanceiro.Contracts.Financeiro.Investimentos;
using Microsoft.Extensions.Caching.Memory;

namespace ControleFinanceiro.Application.Financeiro.Investimentos;

/// <summary>Consulta dos indicadores no Banco Central (implementada na Infrastructure com IHttpClientFactory).</summary>
public interface IIndicadoresBcbClient
{
    /// <summary>Indicador que falhou volta nulo; não lança por falha pontual de uma série.</summary>
    Task<IndicadoresBcbResponse> ObterAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Cache dos indicadores do BCB (LOG-25): resultado completo fica 6 horas; parcial, 30 minutos; se as
/// três séries falharem, nada é guardado e a próxima consulta tenta de novo.
/// </summary>
public sealed class IndicadoresBcbService(IIndicadoresBcbClient cliente, IMemoryCache cache)
{
    private const string CacheKey = "bcb:indicadores";

    public async Task<IndicadoresBcbResponse> ObterAsync(CancellationToken cancellationToken)
    {
        if (cache.TryGetValue(CacheKey, out IndicadoresBcbResponse? cached) && cached is not null)
            return cached;

        var resultado = await cliente.ObterAsync(cancellationToken);
        var presentes = new[] { resultado.SelicAnual, resultado.CdiAnual, resultado.IpcaAcumulado12m }.Count(v => v.HasValue);
        if (presentes > 0)
            cache.Set(CacheKey, resultado, presentes == 3 ? TimeSpan.FromHours(6) : TimeSpan.FromMinutes(30));

        return resultado;
    }
}
