using ControleFinanceiro.Domain.Events;
using ControleFinanceiro.Domain.Financeiro.Events;
using Microsoft.Extensions.Logging;

namespace ControleFinanceiro.Infrastructure.Events.Handlers;

public sealed class ContaPagarLiquidadaEventHandler(ILogger<ContaPagarLiquidadaEventHandler> logger)
    : IDomainEventHandler<ContaPagarLiquidadaEvent>
{
    public Task HandleAsync(ContaPagarLiquidadaEvent domainEvent, CancellationToken cancellationToken = default)
    {
        // Descrição e valor ficam fora do log: são dados financeiros do usuário (SEG-38).
        logger.LogInformation(
            "ContaPagar liquidada: {ContaPagarId} — Data: {DataLiquidacao} — ContaBancaria: {ContaBancariaId}",
            domainEvent.ContaPagarId,
            domainEvent.DataLiquidacao,
            domainEvent.ContaBancariaId);

        return Task.CompletedTask;
    }
}
