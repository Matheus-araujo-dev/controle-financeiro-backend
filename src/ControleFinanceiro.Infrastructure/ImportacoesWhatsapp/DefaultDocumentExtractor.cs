using System.Text;
using ControleFinanceiro.Application.ImportacoesWhatsapp;

namespace ControleFinanceiro.Infrastructure.ImportacoesWhatsapp;

/// <summary>
/// Extrai o texto da importação. O arquivo vem do <see cref="IFileStorage"/> pela chave gravada na
/// importação (no banco por padrão, ARQ-02), e não de um caminho em disco.
/// </summary>
public sealed class DefaultDocumentExtractor(IFileStorage fileStorage) : IDocumentExtractor
{
    private const int TamanhoMaximoBytes = 10 * 1024 * 1024;

    public async Task<DocumentExtractionResult> ExtractAsync(DocumentExtractionRequest request, CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(request.TextoBruto))
        {
            return new DocumentExtractionResult(true, request.TextoBruto.Trim(), 0.94m, null);
        }

        if (string.IsNullOrWhiteSpace(request.CaminhoArquivo))
        {
            return new DocumentExtractionResult(false, null, null, "Não foi possível localizar conteúdo para extração.");
        }

        byte[] bytes;
        try
        {
            await using var stream = await fileStorage.AbrirLeituraAsync(request.CaminhoArquivo, cancellationToken);
            bytes = await LerLimitadoAsync(stream, cancellationToken);
        }
        catch (FileNotFoundException)
        {
            // Inclui importações antigas cujo arquivo estava no disco do container (perdido no deploy).
            return new DocumentExtractionResult(false, null, null, "Arquivo informado não foi encontrado para extração.");
        }

        if (request.MimeType?.Equals("text/plain", StringComparison.OrdinalIgnoreCase) == true)
        {
            return ExtractPlainText(bytes);
        }

        if (IsPdf(request))
        {
            return ExtractPdf(bytes);
        }

        var description = request.MimeType?.StartsWith("image/", StringComparison.OrdinalIgnoreCase) == true
            ? $"Imagem recebida: {request.NomeArquivo}"
            : $"Documento recebido: {request.NomeArquivo}";

        return new DocumentExtractionResult(true, description, 0.78m, null);
    }

    private static async Task<byte[]> LerLimitadoAsync(Stream stream, CancellationToken cancellationToken)
    {
        using var memoria = new MemoryStream();
        var buffer = new byte[81920];
        int lidos;
        while ((lidos = await stream.ReadAsync(buffer, cancellationToken)) > 0)
        {
            if (memoria.Length + lidos > TamanhoMaximoBytes)
                throw new InvalidOperationException("Arquivo da importação excede o limite de leitura.");
            memoria.Write(buffer, 0, lidos);
        }

        return memoria.ToArray();
    }

    private static bool IsPdf(DocumentExtractionRequest request)
    {
        return request.MimeType?.Equals("application/pdf", StringComparison.OrdinalIgnoreCase) == true ||
               request.NomeArquivo?.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) == true;
    }

    private static DocumentExtractionResult ExtractPlainText(byte[] bytes)
    {
        var text = Encoding.UTF8.GetString(bytes).Trim();
        return string.IsNullOrWhiteSpace(text)
            ? new DocumentExtractionResult(false, null, null, "Arquivo informado não possui texto legível.")
            : new DocumentExtractionResult(true, text, 0.90m, null);
    }

    private static DocumentExtractionResult ExtractPdf(byte[] bytes)
    {
        var tokens = PdfTextTokenizer.ExtractTokens(bytes);

        if (tokens.Count == 0)
        {
            return new DocumentExtractionResult(false, null, null, "Arquivo informado não possui texto legível.");
        }

        var normalizedText = TryNormalizeInvoice(tokens, out var text)
            ? text
            : string.Join(Environment.NewLine, tokens);

        return string.IsNullOrWhiteSpace(normalizedText)
            ? new DocumentExtractionResult(false, null, null, "Não foi possível extrair conteúdo útil do PDF informado.")
            : new DocumentExtractionResult(true, normalizedText, CardInvoiceTextNormalizer.IsInvoiceText(normalizedText) ? 0.93m : 0.88m, null);
    }

    /// <summary>LOG-22: falha do reconhecimento de fatura não derruba a extração; fica o texto bruto.</summary>
    private static bool TryNormalizeInvoice(IReadOnlyCollection<string> tokens, out string text)
    {
        try
        {
            return CardInvoiceTextNormalizer.TryNormalize(tokens, out text);
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or OverflowException or IndexOutOfRangeException)
        {
            text = string.Empty;
            return false;
        }
    }
}
