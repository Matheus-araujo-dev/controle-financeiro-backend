using ControleFinanceiro.Application.Anexos;
using ControleFinanceiro.Application.Common.Exceptions;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.Common.Validation;
using ControleFinanceiro.Application.Identidade;
using ControleFinanceiro.Contracts.ImportacoesWhatsapp;
using ControleFinanceiro.Domain.FinanceAI;
using ControleFinanceiro.Domain.ImportacoesWhatsapp;
using ControleFinanceiro.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ControleFinanceiro.Application.ImportacoesWhatsapp;

public interface IImportacaoWhatsappProcessamentoService
{
    Task<ImportacaoWhatsappDetalheResponse> ReceberWebhookAsync(
        ReceberImportacaoWhatsappWebhookRequest request,
        CancellationToken cancellationToken);

    Task<ImportacaoWhatsappDetalheResponse?> ReprocessarAsync(
        Guid id,
        CancellationToken cancellationToken);

    /// <summary>Exclui a importação e os itens; false se não existir. Recusa se já gerou financeiro.</summary>
    Task<bool> ExcluirAsync(Guid id, CancellationToken cancellationToken);
}

public sealed class ImportacaoWhatsappProcessamentoService(
    IAppDbContext dbContext,
    IFileStorage fileStorage,
    IDocumentExtractor documentExtractor,
    IImportSuggestionService importSuggestionService,
    IImportacaoWhatsappQueryService queryService,
    ICurrentUser currentUser,
    IOptions<IdentidadeOptions> identidadeOptions,
    ImportacaoWhatsappSharedHelper helper,
    IAnexoFileStorage anexoFileStorage,
    ILogger<ImportacaoWhatsappProcessamentoService> logger) : IImportacaoWhatsappProcessamentoService
{
    private static readonly string[] MimeTypesSuportados =
    [
        "application/pdf",
        "image/jpeg",
        "image/png",
        "image/webp",
        "text/plain"
    ];

    public async Task<ImportacaoWhatsappDetalheResponse> ReceberWebhookAsync(
        ReceberImportacaoWhatsappWebhookRequest request,
        CancellationToken cancellationToken)
    {
        ValidarWebhook(request);

        var familiaId = await ResolverFamiliaWebhookAsync(request.Remetente, cancellationToken);
        dbContext.DefinirFamiliaCorrente(familiaId);

        var tipoOrigem = MapearTipoOrigem(request.TipoOrigem);
        var importacao = ImportacaoWhatsapp.CriarRecebida(
            tipoOrigem,
            request.Remetente,
            request.TextoBruto,
            request.NomeArquivo,
            null,
            request.MimeType);

        if (!string.IsNullOrWhiteSpace(request.ArquivoBase64))
        {
            try
            {
                var fileStorageResult = await fileStorage.SaveAsync(
                    new FileStorageRequest(
                        familiaId,
                        importacao.Id,
                        request.NomeArquivo!,
                        request.MimeType!,
                        request.ArquivoBase64),
                    cancellationToken);
                importacao.RegistrarArtefatoArmazenado(fileStorageResult.CaminhoArquivo);
            }
            catch (ArgumentException exception)
            {
                throw ValidationExceptionFactory.Create("ArquivoBase64", exception.Message);
            }
        }

        dbContext.ImportacoesWhatsapp.Add(importacao);
        await ProcessarImportacaoAsync(importacao, cancellationToken);
        await dbContext.SaveChangesAsync(cancellationToken);

        return await queryService.ObterPorIdAsync(importacao.Id, cancellationToken)
            ?? throw new InvalidOperationException("Falha ao recuperar a importação processada.");
    }

    public async Task<ImportacaoWhatsappDetalheResponse?> ReprocessarAsync(
        Guid id,
        CancellationToken cancellationToken)
    {
        var importacao = await helper.CarregarImportacaoAsync(id, cancellationToken);
        if (importacao is null)
        {
            return null;
        }

        if (importacao.Status == StatusImportacaoWhatsapp.Confirmado)
        {
            throw ValidationExceptionFactory.Create("Status", "Reabra a importação antes de reprocessar.");
        }

        if (importacao.Itens.Count > 0)
        {
            // INT-37: as contas a receber geradas na revisão dos itens antigos não ficam órfãs.
            await helper.RemoverContasReceberGeradasAsync(importacao.Itens, cancellationToken);
            dbContext.ItensImportadosWhatsapp.RemoveRange(importacao.Itens);
            importacao.SubstituirItens([]);
        }

        await ProcessarImportacaoAsync(importacao, cancellationToken);
        await dbContext.SaveChangesAsync(cancellationToken);

        return await queryService.ObterPorIdAsync(id, cancellationToken);
    }

    /// <summary>
    /// Exclui a importação, os itens e o arquivo recebido. Bloqueio: importação que já
    /// gerou financeiro (conta a pagar de origem ou conta a receber/aproveitada dos itens)
    /// não é excluída — apagar a importação não pode apagar nem órfãr lançamento; cancele
    /// os lançamentos gerados e reabra a importação antes, como nas demais áreas.
    /// </summary>
    public async Task<bool> ExcluirAsync(Guid id, CancellationToken cancellationToken)
    {
        var importacao = await helper.CarregarImportacaoAsync(id, cancellationToken);
        if (importacao is null)
            return false;

        if (importacao.Status == StatusImportacaoWhatsapp.Confirmado)
            throw ValidationExceptionFactory.Create("Status",
                "Importação confirmada não pode ser excluída. Reabra a importação e cancele os lançamentos gerados antes.");

        var gerouFinanceiro = await helper.ImportacaoJaPossuiGeracaoFinanceiraAsync(id, cancellationToken)
            || importacao.Itens.Any(item => item.ContaReceberId.HasValue || item.ContaPagarAproveitadaId.HasValue);
        if (gerouFinanceiro)
            throw ValidationExceptionFactory.Create("Status",
                "Esta importação já gerou lançamentos financeiros e não pode ser excluída. Cancele os lançamentos gerados antes.");

        var anexos = await dbContext.Anexos
            .Where(x => x.ImportacaoWhatsappId == id)
            .ToListAsync(cancellationToken);
        var caminhosAnexos = anexos.Select(x => x.CaminhoArquivo).ToArray();
        dbContext.Anexos.RemoveRange(anexos);
        dbContext.ItensImportadosWhatsapp.RemoveRange(importacao.Itens);
        dbContext.ImportacoesWhatsapp.Remove(importacao);
        await dbContext.SaveChangesAsync(cancellationToken);

        if (!string.IsNullOrWhiteSpace(importacao.CaminhoArquivo))
        {
            try
            {
                await fileStorage.RemoverAsync(importacao.CaminhoArquivo, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Importação {ImportacaoId} excluída, mas o arquivo recebido não foi apagado (órfão).", id);
            }
        }

        await AnexoLimpeza.ApagarArquivosAsync(anexoFileStorage, caminhosAnexos, logger);
        return true;
    }

    private async Task<Guid> ResolverFamiliaWebhookAsync(string remetente, CancellationToken cancellationToken)
    {
        if (currentUser.FamiliaId is { } familiaAutenticada)
        {
            return familiaAutenticada;
        }

        var telefone = WhatsappUsuario.NormalizarTelefone(remetente);
        // Entrada autenticada por webhook: resolve somente o telefone verificado antes de definir o workspace.
        var familiaDoRemetente = await dbContext.WhatsappUsuarios
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(usuario => usuario.Telefone == telefone && usuario.Ativo)
            .Select(usuario => (Guid?)usuario.FamiliaId)
            .FirstOrDefaultAsync(cancellationToken);

        if (familiaDoRemetente.HasValue)
        {
            return familiaDoRemetente.Value;
        }

        // Número desconhecido não entra na fila de revisão de ninguém (SEG-18): o fallback
        // para a família padrão é só para desenvolvimento, ligado explicitamente.
        if (identidadeOptions.Value.AceitarRemetenteDesconhecidoNaFamiliaPadrao
            && identidadeOptions.Value.FamiliaPadraoId is { } familiaPadraoId)
        {
            return familiaPadraoId;
        }

        logger.LogWarning("Importação pelo webhook recusada: remetente sem vínculo de WhatsApp ativo.");

        throw ValidationExceptionFactory.Create("Remetente", "Remetente não está vinculado a uma família ativa.");
    }

    private async Task ProcessarImportacaoAsync(ImportacaoWhatsapp importacao, CancellationToken cancellationToken)
    {
        importacao.MarcarEmProcessamento();
        try
        {
            var extractionResult = await documentExtractor.ExtractAsync(
                new DocumentExtractionRequest(
                    importacao.TextoBruto,
                    importacao.NomeArquivo,
                    importacao.MimeType,
                    importacao.CaminhoArquivo),
                cancellationToken);

            if (!extractionResult.Success || string.IsNullOrWhiteSpace(extractionResult.TextoExtraido))
            {
                importacao.RegistrarErroExtracao(extractionResult.MensagemErro ?? "Não foi possível extrair conteúdo da importação.");
                return;
            }

            importacao.RegistrarExtracaoComSucesso(extractionResult.Confianca);

            var itens = await importSuggestionService.GenerateAsync(
                new ImportSuggestionRequest(
                    importacao.TipoOrigem,
                    importacao.Remetente,
                    extractionResult.TextoExtraido,
                    importacao.NomeArquivo,
                    importacao.MimeType),
                cancellationToken);

            var itensGerados = itens
                .Select(item =>
                {
                    var payload = ImportacaoWhatsappSuggestionPayload.Parse(item.PayloadSugeridoJson);
                    return ItemImportadoWhatsapp.Criar(
                        importacao.Id,
                        item.TipoSugestao,
                        item.PayloadSugeridoJson,
                        payload.BuildLearningKey());
                })
                .ToArray();

            importacao.SubstituirItens(itensGerados);
            dbContext.ItensImportadosWhatsapp.AddRange(itensGerados);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Falha ao extrair/sugerir itens da importação {ImportacaoId}.", importacao.Id);
            importacao.RegistrarErroExtracao("Falha ao integrar com o extrator ou a heuristica da importacao.");
        }
    }

    private static void ValidarWebhook(ReceberImportacaoWhatsappWebhookRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Remetente))
        {
            throw ValidationExceptionFactory.Create("Remetente", "Remetente é obrigatório.");
        }

        if (string.IsNullOrWhiteSpace(request.TextoBruto) && string.IsNullOrWhiteSpace(request.ArquivoBase64))
        {
            throw ValidationExceptionFactory.Create("TextoBruto", "Informe texto bruto ou arquivo para processar a importacao.");
        }

        if (!string.IsNullOrWhiteSpace(request.ArquivoBase64))
        {
            if (string.IsNullOrWhiteSpace(request.NomeArquivo))
            {
                throw ValidationExceptionFactory.Create("NomeArquivo", "Nome do arquivo é obrigatório quando houver artefato.");
            }

            if (string.IsNullOrWhiteSpace(request.MimeType))
            {
                throw ValidationExceptionFactory.Create("MimeType", "Mime type é obrigatório quando houver artefato.");
            }

            if (!MimeTypesSuportados.Contains(request.MimeType.Trim(), StringComparer.OrdinalIgnoreCase))
            {
                throw ValidationExceptionFactory.Create("MimeType", "Mime type não suportado para importação.");
            }
        }
    }

    private static TipoOrigemImportacaoWhatsapp MapearTipoOrigem(TipoOrigemImportacaoWhatsappRequest tipoOrigem)
    {
        return tipoOrigem switch
        {
            TipoOrigemImportacaoWhatsappRequest.Texto => TipoOrigemImportacaoWhatsapp.Texto,
            TipoOrigemImportacaoWhatsappRequest.Imagem => TipoOrigemImportacaoWhatsapp.Imagem,
            TipoOrigemImportacaoWhatsappRequest.Pdf => TipoOrigemImportacaoWhatsapp.Pdf,
            TipoOrigemImportacaoWhatsappRequest.Arquivo => TipoOrigemImportacaoWhatsapp.Arquivo,
            _ => throw new ApplicationValidationException("Um ou mais campos são inválidos.", new Dictionary<string, string[]>
            {
                ["TipoOrigem"] = ["Tipo de origem inválido."]
            })
        };
    }
}
