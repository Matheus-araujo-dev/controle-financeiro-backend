using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.FinanceAI;
using ControleFinanceiro.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ControleFinanceiro.Application.Common;

/// <summary>
/// Limpeza diária do que só cresce: refresh tokens vencidos (SEG-25), confirmações de
/// escrita do agente vencidas (SEG-12) e arquivos gerados pelo agente além da retenção (SEG-16).
/// </summary>
public sealed class LimpezaPeriodicaService(
    IAppDbContext db,
    IAgentFileService arquivos,
    IClock clock,
    ILogger<LimpezaPeriodicaService> logger)
{
    public async Task ExecutarAsync(CancellationToken cancellationToken)
    {
        var agora = clock.UtcNow;

        // Revogados continuam até vencer: um token já trocado que reaparece ainda dispara a
        // detecção de reuso. Depois de vencido, não serve para nada.
        var tokens = await db.RefreshTokens
            .Where(t => t.ExpiraEmUtc < agora)
            .ExecuteDeleteAsync(cancellationToken);

        var confirmacoes = await db.ConfirmacoesAgente
            .IgnoreQueryFilters()
            .Where(c => c.ExpiraEmUtc < agora)
            .ExecuteDeleteAsync(cancellationToken);

        var arquivosRemovidos = await arquivos.RemoverAnterioresAsync(agora - LimitesGeracaoConteudo.Retencao, cancellationToken);

        logger.LogInformation(
            "Limpeza periódica: {Tokens} refresh tokens, {Confirmacoes} confirmações do agente e {Arquivos} arquivos gerados removidos.",
            tokens, confirmacoes, arquivosRemovidos);
    }
}
