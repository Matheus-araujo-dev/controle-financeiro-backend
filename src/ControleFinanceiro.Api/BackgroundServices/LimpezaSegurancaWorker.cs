using ControleFinanceiro.Application.Common;

namespace ControleFinanceiro.Api.BackgroundServices;

/// <summary>Executa a <see cref="LimpezaPeriodicaService"/> na inicialização e a cada 24h.</summary>
public sealed class LimpezaSegurancaWorker(
    IServiceScopeFactory scopeFactory,
    ILogger<LimpezaSegurancaWorker> logger,
    EstadoMigracoes estadoMigracoes) : BackgroundService
{
    private static readonly TimeSpan Intervalo = TimeSpan.FromHours(24);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await estadoMigracoes.AguardarAsync(stoppingToken);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<LimpezaPeriodicaService>().ExecutarAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Erro na limpeza periódica de tokens, confirmações e arquivos gerados.");
            }

            try
            {
                await Task.Delay(Intervalo, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }
}
