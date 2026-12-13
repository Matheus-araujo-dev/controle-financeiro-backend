using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace ControleFinanceiro.Api.BackgroundServices;

/// <summary>Prontidão: a API só está pronta depois que as migrations da inicialização foram aplicadas.</summary>
public sealed class MigracoesHealthCheck(EstadoMigracoes estado) : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default) =>
        Task.FromResult(estado.Situacao switch
        {
            SituacaoMigracoes.Concluidas => HealthCheckResult.Healthy("Migrations aplicadas."),
            SituacaoMigracoes.Falharam => HealthCheckResult.Unhealthy("Falha ao aplicar as migrations."),
            _ => HealthCheckResult.Unhealthy("Migrations em andamento.")
        });
}
