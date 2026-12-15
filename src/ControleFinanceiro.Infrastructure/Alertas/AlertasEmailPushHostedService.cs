using ControleFinanceiro.Application.FinanceAI;
using ControleFinanceiro.Application.Notificacoes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ControleFinanceiro.Infrastructure.Alertas;

/// <summary>
/// Job dos alertas configuráveis (push/e-mail). Roda a cada <see cref="AlertasConfiguraveisOptions.IntervaloMinutos"/>;
/// quem decide se é hora de enviar para cada usuário são os horários dele (<see cref="AgendaAlertas"/>).
/// Rodar de novo (outra instância, deploy) é seguro: cada item é deduplicado no banco.
/// </summary>
public sealed class AlertasEmailPushHostedService(
    IServiceProvider serviceProvider,
    IOptions<AlertasConfiguraveisOptions> options,
    ILogger<AlertasEmailPushHostedService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var intervalo = TimeSpan.FromMinutes(Math.Max(1, options.Value.IntervaloMinutos));
        logger.LogInformation("Serviço de alertas email/push iniciado. Verificação a cada {Intervalo}.", intervalo);

        while (!stoppingToken.IsCancellationRequested)
        {
            await ExecutarAlertasAsync(stoppingToken);
            try
            {
                await Task.Delay(intervalo, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private async Task ExecutarAlertasAsync(CancellationToken ct)
    {
        try
        {
            await ControleFinanceiro.Application.Common.WorkspaceJobRunner.RunAsync<AlertasEmailPushService>(
                serviceProvider.GetRequiredService<IServiceScopeFactory>(), (service, token) => service.ProcessarAsync(token), logger, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Encerrando.
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Erro ao processar alertas email/push.");
        }
    }
}
