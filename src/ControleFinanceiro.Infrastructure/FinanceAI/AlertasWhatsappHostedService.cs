using ControleFinanceiro.Infrastructure.Alertas;
using ControleFinanceiro.Application.FinanceAI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ControleFinanceiro.Infrastructure.FinanceAI;

/// <summary>
/// Executa os alertas de vencimento WhatsApp uma vez por dia no horário configurado.
/// </summary>
public sealed class AlertasWhatsappHostedService(
    IServiceProvider serviceProvider,
    IOptions<AlertasWhatsappOptions> options,
    ILogger<AlertasWhatsappHostedService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("Serviço de alertas WhatsApp iniciado. Horário: {Hora:00}:{Minuto:00}.",
            options.Value.HoraExecucao, options.Value.MinutoExecucao);

        var naSubida = true;
        while (!stoppingToken.IsCancellationRequested)
        {
            // LOG-23: horário em Brasília; na subida, executa logo se o horário de hoje já passou.
            var espera = AgendaDiaria.Espera(DateTime.UtcNow, Horario(), naSubida);
            naSubida = false;

            logger.LogDebug("Próxima execução de alertas em {Espera:hh\\:mm\\:ss}", espera);

            try
            {
                await Task.Delay(espera, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            await ExecutarAlertasAsync(stoppingToken);
        }
    }

    private async Task ExecutarAlertasAsync(CancellationToken ct)
    {
        try
        {
            await ControleFinanceiro.Application.Common.WorkspaceJobRunner.RunAsync<AlertasVencimentoService>(
                    serviceProvider.GetRequiredService<IServiceScopeFactory>(), (service, token) => service.ProcessarAsync(token), logger, ct);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Erro ao processar alertas de vencimento WhatsApp.");
        }
    }

    /// <summary>Horário diário em Brasília.</summary>
    private TimeOnly Horario() => new(options.Value.HoraExecucao, options.Value.MinutoExecucao);
}

public sealed class AlertasWhatsappOptions
{
    public const string SectionName = "AlertasWhatsapp";

    /// <summary>Hora do dia para executar (0–23). Padrão: 8.</summary>
    public int HoraExecucao { get; set; } = 8;

    /// <summary>Minuto para executar (0–59). Padrão: 0.</summary>
    public int MinutoExecucao { get; set; } = 0;
}
