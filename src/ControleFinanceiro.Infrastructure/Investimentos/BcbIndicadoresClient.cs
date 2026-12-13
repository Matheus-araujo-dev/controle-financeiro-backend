using System.Globalization;
using System.Text.Json;
using ControleFinanceiro.Application.Financeiro.Investimentos;
using ControleFinanceiro.Contracts.Financeiro.Investimentos;
using Microsoft.Extensions.Logging;

namespace ControleFinanceiro.Infrastructure.Investimentos;

/// <summary>Séries do SGS do Banco Central (SELIC 4189, CDI 4392, IPCA 12 meses 13522) — LOG-25.</summary>
public sealed class BcbIndicadoresClient(HttpClient http, ILogger<BcbIndicadoresClient> logger) : IIndicadoresBcbClient
{
    public const string BaseAddress = "https://api.bcb.gov.br/";

    public async Task<IndicadoresBcbResponse> ObterAsync(CancellationToken cancellationToken)
    {
        var selic = await SerieAsync(4189, cancellationToken);
        var cdi = await SerieAsync(4392, cancellationToken);
        var ipca = await SerieAsync(13522, cancellationToken);
        return new IndicadoresBcbResponse(selic, cdi, ipca, DateTime.UtcNow);
    }

    private async Task<decimal?> SerieAsync(int serie, CancellationToken cancellationToken)
    {
        try
        {
            var json = await http.GetStringAsync($"dados/serie/bcdata.sgs.{serie}/dados/ultimos/1?formato=json", cancellationToken);
            return LerValor(json);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            if (cancellationToken.IsCancellationRequested)
                throw;
            logger.LogWarning(ex, "Falha ao consultar a série {Serie} do BCB.", serie);
            return null;
        }
    }

    /// <summary>Formato: [{"data":"01/01/2024","valor":"10.75"}].</summary>
    internal static decimal? LerValor(string json)
    {
        using var documento = JsonDocument.Parse(json);
        if (documento.RootElement.ValueKind != JsonValueKind.Array || documento.RootElement.GetArrayLength() == 0)
            return null;
        var valor = documento.RootElement[0].TryGetProperty("valor", out var campo) ? campo.GetString() : null;
        return decimal.TryParse(valor?.Replace(',', '.'), NumberStyles.Number, CultureInfo.InvariantCulture, out var v) ? v : null;
    }
}
