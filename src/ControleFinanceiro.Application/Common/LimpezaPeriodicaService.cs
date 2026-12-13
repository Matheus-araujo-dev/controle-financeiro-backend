using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.FinanceAI;
using ControleFinanceiro.Application.ImportacoesWhatsapp;
using ControleFinanceiro.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ControleFinanceiro.Application.Common;

/// <summary>
/// Limpeza diária do que só cresce: refresh tokens vencidos (SEG-25), confirmações de
/// escrita do agente vencidas (SEG-12), arquivos gerados pelo agente além da retenção (SEG-16),
/// auditoria além de <see cref="RetencaoDadosOptions.AuditoriaDias"/> (SEG-11) e arquivos de
/// importação além de <see cref="RetencaoDadosOptions.ArquivosImportacaoDias"/> (SEG-38).
/// </summary>
public sealed class LimpezaPeriodicaService(
    IAppDbContext db,
    IAgentFileService arquivos,
    IRetencaoAuditoria auditoria,
    IFileStorage arquivosImportacao,
    IOptions<RetencaoDadosOptions> retencao,
    IClock clock,
    ILogger<LimpezaPeriodicaService> logger)
{
    /// <summary>Dias que uma chave de idempotência fica guardada antes do expurgo.</summary>
    public const int RetencaoChavesIdempotenciaDias = 7;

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

        // R2-BE-13: a chave só serve para repetir um envio recente (duplo clique, reenvio após
        // timeout). Roda sem workspace, então ignora o filtro de família.
        var limiteChaves = agora.AddDays(-RetencaoChavesIdempotenciaDias);
        var chaves = await db.ChavesIdempotencia
            .IgnoreQueryFilters()
            .Where(c => c.CreatedAtUtc < limiteChaves)
            .ExecuteDeleteAsync(cancellationToken);

        var arquivosRemovidos = await arquivos.RemoverAnterioresAsync(agora - LimitesGeracaoConteudo.Retencao, cancellationToken);

        var prazos = retencao.Value;
        var auditoriaRemovida = 0;
        var importacoesRemovidas = 0;
        if (prazos.Habilitada)
        {
            if (prazos.AuditoriaDias > 0)
                auditoriaRemovida = await auditoria.RemoverAnterioresAsync(agora.AddDays(-prazos.AuditoriaDias), cancellationToken);
            if (prazos.ArquivosImportacaoDias > 0)
                importacoesRemovidas = await RemoverArquivosImportacaoAsync(agora.AddDays(-prazos.ArquivosImportacaoDias), cancellationToken);
        }

        logger.LogInformation(
            "Retenção: {Auditoria} linhas de auditoria e arquivos de {Importacoes} importações removidos.",
            auditoriaRemovida, importacoesRemovidas);

        logger.LogInformation(
            "Limpeza periódica: {Tokens} refresh tokens, {Confirmacoes} confirmações do agente, {Chaves} chaves de idempotência e {Arquivos} arquivos gerados removidos.",
            tokens, confirmacoes, chaves, arquivosRemovidos);
    }

    private const int LoteArquivosImportacao = 200;

    /// <summary>
    /// Apaga, pelo <see cref="IFileStorage"/>, o arquivo das importações recebidas antes do limite e
    /// esquece o caminho; a importação e os itens continuam. Roda sem workspace, então ignora o filtro de família.
    /// </summary>
    private async Task<int> RemoverArquivosImportacaoAsync(DateTime limiteUtc, CancellationToken cancellationToken)
    {
        var total = 0;
        while (true)
        {
            var lote = await db.ImportacoesWhatsapp
                .IgnoreQueryFilters()
                .Where(i => i.CaminhoArquivo != null && i.CreatedAtUtc < limiteUtc)
                .OrderBy(i => i.CreatedAtUtc)
                .Take(LoteArquivosImportacao)
                .ToListAsync(cancellationToken);
            if (lote.Count == 0) return total;

            foreach (var importacao in lote)
            {
                await arquivosImportacao.RemoverAsync(importacao.CaminhoArquivo!, cancellationToken);
                importacao.DescartarArquivo();
            }

            await db.SaveChangesAsync(cancellationToken);
            total += lote.Count;
            if (lote.Count < LoteArquivosImportacao) return total;
        }
    }
}
