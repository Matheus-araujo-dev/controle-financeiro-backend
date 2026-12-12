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
