using ControleFinanceiro.Application.Anexos;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Domain.Anexos;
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
    IAnexoFileStorage arquivosAnexos,
    IOptions<RetencaoDadosOptions> retencao,
    IClock clock,
    ILogger<LimpezaPeriodicaService> logger,
    Privacidade.PrivacidadeAppService privacidade,
    Conciliacao.ImportacaoFaturaAppService? importacoesFatura = null,
    Lixeira.LixeiraAppService? lixeira = null,
    IDesfazerOperacao? desfazer = null)
{
    /// <summary>Por quanto tempo o retrato para "Desfazer" é guardado (o prazo de desfazer é bem menor).</summary>
    public static readonly TimeSpan RetencaoRegistrosDesfazer = TimeSpan.FromHours(1);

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

        var anexosOrfaos = await RemoverAnexosOrfaosAsync(cancellationToken);

        // Lixeira: o que passou de 30 dias sai de vez; retratos de desfazer vencidos também.
        if (lixeira is not null)
        {
            var expurgados = await lixeira.ExpurgarAsync(cancellationToken);
            if (expurgados > 0)
                logger.LogInformation("Limpeza periódica: {Total} registro(s) expurgado(s) da lixeira.", expurgados);
        }

        if (desfazer is not null)
            await desfazer.RemoverAnterioresAsync(agora - RetencaoRegistrosDesfazer, cancellationToken);

        // LGPD: família excluída pelo fluxo com confirmação que ainda tem dados (falha no expurgo
        // imediato). Família desativada antes de o expurgo existir não entra.
        var familiasExpurgadas = await privacidade.ExpurgarFamiliasDesativadasAsync(cancellationToken);
        if (familiasExpurgadas > 0)
            logger.LogInformation("Limpeza periódica: {Familias} família(s) desativada(s) expurgada(s).", familiasExpurgadas);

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
            if (prazos.ImportacoesFaturaTerminadasDias > 0 && importacoesFatura is not null)
            {
                var envios = await importacoesFatura.RemoverTerminadasAntesDeAsync(
                    agora.AddDays(-prazos.ImportacoesFaturaTerminadasDias), cancellationToken);
                if (envios > 0)
                    logger.LogInformation("Retenção: {Envios} registros de envio de fatura terminados removidos.", envios);
            }
        }

        logger.LogInformation(
            "Retenção: {Auditoria} linhas de auditoria e arquivos de {Importacoes} importações removidos.",
            auditoriaRemovida, importacoesRemovidas);

        logger.LogInformation(
            "Limpeza periódica: {Tokens} refresh tokens, {Confirmacoes} confirmações do agente, {Chaves} chaves de idempotência, {Anexos} vínculos de anexo órfãos e {Arquivos} arquivos gerados removidos.",
            tokens, confirmacoes, chaves, anexosOrfaos, arquivosRemovidos);
    }

    private const int LoteAnexosOrfaos = 200;

    /// <summary>
    /// R2-BE-35: o vínculo de anexo é polimórfico (sem FK para a conta). Os caminhos que excluem
    /// contas fisicamente (ex.: reprocessar/descartar uma importação) não o conhecem, então a
    /// limpeza recolhe os vínculos cujo dono não existe mais, o anexo que ficar sem vínculo e o
    /// arquivo dele. Roda sem workspace, então ignora o filtro de família.
    /// </summary>
    private async Task<int> RemoverAnexosOrfaosAsync(CancellationToken cancellationToken)
    {
        var total = 0;
        while (true)
        {
            var orfaos = await db.AnexoVinculos
                .IgnoreQueryFilters()
                .Where(v =>
                    (v.TipoEntidade == TipoEntidadeAnexo.ContaPagar &&
                     !db.ContasPagar.IgnoreQueryFilters().Any(c => c.Id == v.EntidadeId)) ||
                    (v.TipoEntidade == TipoEntidadeAnexo.ContaReceber &&
                     !db.ContasReceber.IgnoreQueryFilters().Any(c => c.Id == v.EntidadeId)))
                .OrderBy(v => v.Id)
                .Take(LoteAnexosOrfaos)
                .ToListAsync(cancellationToken);
            if (orfaos.Count == 0) return total;

            var idsVinculos = orfaos.Select(v => v.Id).ToArray();
            var anexoIds = orfaos.Select(v => v.AnexoId).Distinct().ToArray();
            var anexosSemVinculo = await db.Anexos
                .IgnoreQueryFilters()
                .Where(a => anexoIds.Contains(a.Id) &&
                            !db.AnexoVinculos.IgnoreQueryFilters().Any(v => v.AnexoId == a.Id && !idsVinculos.Contains(v.Id)))
                .ToListAsync(cancellationToken);

            db.AnexoVinculos.RemoveRange(orfaos);
            db.Anexos.RemoveRange(anexosSemVinculo);
            await db.SaveChangesAsync(cancellationToken);
            await AnexoLimpeza.ApagarArquivosAsync(
                arquivosAnexos, anexosSemVinculo.Select(a => a.CaminhoArquivo).ToArray(), logger);

            total += orfaos.Count;
            if (orfaos.Count < LoteAnexosOrfaos) return total;
        }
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
