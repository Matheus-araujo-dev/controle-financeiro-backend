using System.Text;

namespace ControleFinanceiro.Application.Financeiro.Importacao;

/// <summary>
/// Limite do upload do PDF de fatura (SEG-20): 20 MB — o mesmo teto do documento anexado
/// ao agente — e assinatura <c>%PDF-</c> conferida antes de o arquivo ir ao parser.
/// </summary>
public static class PdfFaturaUpload
{
    public const long MaxBytes = 20L * 1024 * 1024;
    public const long MaxRequestBytes = MaxBytes + 1024 * 1024;
    public const string MensagemLimite = "O PDF deve ter até 20 MB.";

    /// <summary>Teto de CSV, TXT e OFX de fatura: o mesmo do endpoint de prévia.</summary>
    public const long MaxBytesTexto = 5L * 1024 * 1024;
    public const string MensagemLimiteTexto = "O arquivo CSV ou OFX deve ter até 5 MB.";

    /// <summary>
    /// Copia o envio para um arquivo temporário (apagado ao fechar), recusando o que passar do limite
    /// antes de qualquer leitura pelo parser.
    /// </summary>
    public static async Task<FileStream> BufferizarAsync(Stream arquivo, long limite, Exception limiteExcedido, CancellationToken ct)
    {
        var buffer = new FileStream(Path.Combine(Path.GetTempPath(), Path.GetRandomFileName()),
            FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 81920,
            FileOptions.Asynchronous | FileOptions.DeleteOnClose);
        try
        {
            var chunk = new byte[81920];
            int read;
            while ((read = await arquivo.ReadAsync(chunk, ct)) > 0)
            {
                if (buffer.Length + read > limite) throw limiteExcedido;
                await buffer.WriteAsync(chunk.AsMemory(0, read), ct);
            }

            buffer.Position = 0;
            return buffer;
        }
        catch
        {
            await buffer.DisposeAsync();
            throw;
        }
    }

    /// <summary>A especificação admite bytes antes do cabeçalho, dentro do primeiro KB.</summary>
    private const int JanelaCabecalho = 1024;

    private static readonly byte[] Assinatura = Encoding.ASCII.GetBytes("%PDF-");

    /// <summary>Lê o início do stream (que precisa ser posicionável) e volta à posição original.</summary>
    public static async Task<bool> TemAssinaturaPdfAsync(Stream stream, CancellationToken ct)
    {
        var inicio = stream.Position;
        var buffer = new byte[JanelaCabecalho];
        var lidos = 0;
        int n;
        while (lidos < buffer.Length && (n = await stream.ReadAsync(buffer.AsMemory(lidos), ct)) > 0)
            lidos += n;
        stream.Position = inicio;

        return buffer.AsSpan(0, lidos).IndexOf(Assinatura) >= 0;
    }
}
