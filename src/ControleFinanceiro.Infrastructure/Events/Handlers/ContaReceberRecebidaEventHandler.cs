using ControleFinanceiro.Domain.Events;
using ControleFinanceiro.Domain.Financeiro.Events;
using Microsoft.Extensions.Logging;

namespace ControleFinanceiro.Infrastructure.Events.Handlers;

public sealed class ContaReceberRecebidaEventHandler(ILogger<ContaReceberRecebidaEventHandler> logger)
    : IDomainEventHandler<ContaReceberRecebidaEvent>
{
    public Task HandleAsync(ContaReceberRecebidaEvent domainEvent, CancellationToken cancellationToken = default)
    {
        // Descrição e valor ficam fora do log: são dados financeiros do usuário (SEG-38).
        logger.LogInformation(
            "ContaReceber recebida: {ContaReceberId} — Data: {DataLiquidacao} — Pagador: {PagadorId} — ContaBancaria: {ContaBancariaId}",
            domainEvent.ContaReceberId,
            domainEvent.DataLiquidacao,
            domainEvent.PagadorId,
            domainEvent.ContaBancariaId);

        return Task.CompletedTask;
    }
}
