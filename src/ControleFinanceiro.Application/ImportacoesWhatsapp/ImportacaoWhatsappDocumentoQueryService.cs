using ControleFinanceiro.Application.Common.Persistence;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Application.ImportacoesWhatsapp;

public interface IImportacaoWhatsappDocumentoQueryService
{
    /// <summary>
    /// Documento original de uma importação da família corrente. Nulo se a importação não existir (ou
    /// for de outra família); <see cref="DocumentoImportacaoWhatsappResult.Conteudo"/> nulo se não
    /// houver arquivo (mensagem de texto) ou se ele já foi removido pela retenção (SEG-38).
    /// </summary>
    Task<DocumentoImportacaoWhatsappResult?> ObterDocumentoAsync(Guid id, CancellationToken cancellationToken);
}

/// <summary>UX-W-23: download do documento recebido pelo WhatsApp, pelo <see cref="IFileStorage"/> (ARQ-02).</summary>
public sealed class ImportacaoWhatsappDocumentoQueryService(IAppDbContext dbContext, IFileStorage fileStorage)
    : IImportacaoWhatsappDocumentoQueryService
{
    public async Task<DocumentoImportacaoWhatsappResult?> ObterDocumentoAsync(Guid id, CancellationToken cancellationToken)
    {
        var importacao = await dbContext.ImportacoesWhatsapp.AsNoTracking()
            .Where(x => x.Id == id)
            .Select(x => new { x.CaminhoArquivo, x.NomeArquivo, x.MimeType })
            .SingleOrDefaultAsync(cancellationToken);
        if (importacao is null) return null;

        var nome = DocumentoImportacaoWhatsappResult.NomeSeguro(importacao.NomeArquivo);
        var tipo = DocumentoImportacaoWhatsappResult.TipoSeguro(importacao.MimeType);
        if (string.IsNullOrWhiteSpace(importacao.CaminhoArquivo))
            return new DocumentoImportacaoWhatsappResult(null, tipo, nome);

        try
        {
            var conteudo = await fileStorage.AbrirLeituraAsync(importacao.CaminhoArquivo, cancellationToken);
            return new DocumentoImportacaoWhatsappResult(conteudo, tipo, nome);
        }
        catch (FileNotFoundException)
        {
            return new DocumentoImportacaoWhatsappResult(null, tipo, nome);
        }
    }
}

public sealed record DocumentoImportacaoWhatsappResult(Stream? Conteudo, string ContentType, string NomeArquivo)
{
    public const string MensagemArquivoIndisponivel =
        "O documento desta importação não está mais disponível (arquivos são guardados por 90 dias).";

    public const int TamanhoMaximoNome = 150;

    private const string NomePadrao = "documento";

    // Só tipos que o navegador não executa; o resto sai como binário. A resposta já leva nosniff e
    // Content-Disposition: attachment.
    private static readonly HashSet<string> TiposPermitidos = new(StringComparer.Ordinal)
    {
        "application/pdf",
        "image/jpeg",
        "image/png",
        "image/webp",
        "image/gif",
        "image/heic",
        "text/plain",
        "text/csv",
        "application/vnd.ms-excel",
        "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        "application/x-ofx"
    };

    /// <summary>Nome vindo do remetente: sem diretórios, aspas, controle ou caracteres inválidos, com tamanho limitado.</summary>
    public static string NomeSeguro(string? nomeOriginal)
    {
        if (string.IsNullOrWhiteSpace(nomeOriginal)) return NomePadrao;

        var semCaminho = nomeOriginal.Replace('\\', '/');
        semCaminho = semCaminho[(semCaminho.LastIndexOf('/') + 1)..];
        var invalidos = Path.GetInvalidFileNameChars();
        var limpo = new string(semCaminho
            .Select(c => char.IsControl(c) || c is '"' or ';' or '<' or '>' or '|' or '*' or '?' or ':' || invalidos.Contains(c) ? '_' : c)
            .ToArray()).Trim().Trim('.');
        if (limpo.Length == 0) return NomePadrao;
        if (limpo.Length <= TamanhoMaximoNome) return limpo;

        var extensao = Path.GetExtension(limpo);
        if (extensao.Length > 10) extensao = string.Empty;
        return limpo[..(TamanhoMaximoNome - extensao.Length)] + extensao;
    }

    public static string TipoSeguro(string? mimeType)
    {
        var tipo = mimeType?.Split(';')[0].Trim().ToLowerInvariant();
        return tipo is not null && TiposPermitidos.Contains(tipo) ? tipo : "application/octet-stream";
    }
}
