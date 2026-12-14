using ControleFinanceiro.Application.Conciliacao;

namespace ControleFinanceiro.Api.BackgroundServices;

/// <summary>
/// Processa em segundo plano os arquivos de fatura enviados (leitura, OCR, detecção e sugestões).
/// A fila é o banco: na subida, o que ficou em "processando" é retomado.
/// </summary>
public sealed class ImportacaoFaturaWorker(
    ImportacaoFaturaExecutor executor,
    ILogger<ImportacaoFaturaWorker> logger,
    EstadoMigracoes estadoMigracoes) : BackgroundService
{
    private static readonly TimeSpan IntervaloExpiracao = TimeSpan.FromHours(1);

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

        var proximaExpiracao = DateTime.UtcNow;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await executor.ProcessarPendentesAsync(stoppingToken);
                if (DateTime.UtcNow >= proximaExpiracao)
                {
                    proximaExpiracao = DateTime.UtcNow + IntervaloExpiracao;
                    await executor.ExpirarAguardandoAsync(stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Erro ao processar a fila de importação de faturas.");
            }

            try
            {
                await executor.AguardarSinalAsync(stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }
}
