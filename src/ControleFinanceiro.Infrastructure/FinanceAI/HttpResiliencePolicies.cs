using Microsoft.Extensions.Logging;
using Polly;
using Polly.Extensions.Http;

namespace ControleFinanceiro.Infrastructure.FinanceAI;

/// <summary>
/// Políticas de resiliência aplicadas aos HttpClients que falam com provedores externos.
/// <see cref="RetryPolicy"/> (bridge WhatsApp): backoff exponencial + jitter em transitórios (5xx, 408, rede).
/// <see cref="RetryPolicyLlm"/> (LLM e transcrição): uma tentativa extra só em 429/529/falha de conexão.
/// </summary>
internal static class HttpResiliencePolicies
{
    public static IAsyncPolicy<HttpResponseMessage> RetryPolicy(ILogger logger, string clientName)
    {
        var jitter = new Random();

        return HttpPolicyExtensions
            .HandleTransientHttpError()
            .WaitAndRetryAsync(
                retryCount: 3,
                sleepDurationProvider: attempt =>
                    TimeSpan.FromMilliseconds(Math.Pow(2, attempt) * 200)
                    + TimeSpan.FromMilliseconds(jitter.Next(0, 250)),
                onRetry: (outcome, delay, attempt, _) =>
                    logger.LogWarning(
                        "Tentativa {Attempt} para {Client} após falha transitória ({Status}); aguardando {Delay}ms.",
                        attempt,
                        clientName,
                        outcome.Result?.StatusCode,
                        delay.TotalMilliseconds));
    }

    /// <summary>
    /// Retry dos provedores de LLM e de transcrição (PERF-08): a chamada é um POST cobrado e não idempotente,
    /// então 5xx não é repetido (a resposta pode ter sido gerada e cobrada). Só uma nova tentativa, e só quando
    /// o provedor recusou sem processar: 429 (limite), 529 (sobrecarga) ou falha de conexão.
    /// </summary>
    public static IAsyncPolicy<HttpResponseMessage> RetryPolicyLlm(ILogger logger, string clientName)
    {
        var jitter = new Random();

        return Policy<HttpResponseMessage>
            .Handle<HttpRequestException>()
            .OrResult(resposta => (int)resposta.StatusCode is 429 or 529)
            .WaitAndRetryAsync(
                retryCount: 1,
                sleepDurationProvider: _ => TimeSpan.FromMilliseconds(800 + jitter.Next(0, 400)),
                onRetry: (outcome, delay, attempt, _) =>
                    logger.LogWarning(
                        "Nova tentativa para {Client} após recusa do provedor ({Status}); aguardando {Delay}ms.",
                        clientName,
                        outcome.Result?.StatusCode,
                        delay.TotalMilliseconds));
    }

    public static IAsyncPolicy<HttpResponseMessage> CircuitBreakerPolicy(ILogger logger, string clientName)
    {
        return HttpPolicyExtensions
            .HandleTransientHttpError()
            .CircuitBreakerAsync(
                handledEventsAllowedBeforeBreaking: 5,
                durationOfBreak: TimeSpan.FromSeconds(30),
                onBreak: (outcome, breakDelay) =>
                    logger.LogError(
                        "Circuit breaker ABERTO para {Client} por {Delay}s após falhas repetidas ({Status}).",
                        clientName,
                        breakDelay.TotalSeconds,
                        outcome.Result?.StatusCode),
                onReset: () => logger.LogInformation("Circuit breaker RESTAURADO para {Client}.", clientName));
    }
}
