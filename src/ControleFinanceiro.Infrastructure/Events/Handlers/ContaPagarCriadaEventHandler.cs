using ControleFinanceiro.Domain.Events;
using ControleFinanceiro.Domain.Financeiro.Events;
using Microsoft.Extensions.Logging;

namespace ControleFinanceiro.Infrastructure.Events.Handlers;

public sealed class ContaPagarCriadaEventHandler(ILogger<ContaPagarCriadaEventHandler> logger)
    : IDomainEventHandler<ContaPagarCriadaEvent>
{
    public Task HandleAsync(ContaPagarCriadaEvent domainEvent, CancellationToken cancellationToken = default)
    {
        // Descrição e valor ficam fora do log: são dados financeiros do usuário (SEG-38).
        logger.LogInformation(
            "ContaPagar criada: {ContaPagarId} — Vencimento: {DataVencimento} — Recebedor: {RecebedorId} — Parcela: {NumeroParcela}/{QuantidadeParcelas}",
            domainEvent.ContaPagarId,
            domainEvent.DataVencimento,
            domainEvent.RecebedorId,
            domainEvent.NumeroParcela,
            domainEvent.QuantidadeParcelas);

        return Task.CompletedTask;
    }
}
