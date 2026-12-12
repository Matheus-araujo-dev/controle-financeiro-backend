namespace ControleFinanceiro.Application.FinanceAI;

/// <summary>
/// Tamanho máximo dos anexos do agente (SEG-08). Imagem e áudio são lidos
/// inteiros e enviados ao provedor em base64; documentos são lidos e truncados.
/// </summary>
public static class LimitesAnexoAgente
{
    private const long Megabyte = 1024 * 1024;

    public const long MaximoImagemOuAudioBytes = 10 * Megabyte;

    public const long MaximoDocumentoBytes = 20 * Megabyte;

    /// <summary>Teto do corpo multipart: o maior anexo mais folga para os campos do formulário.</summary>
    public const long MaximoRequisicaoBytes = MaximoDocumentoBytes + Megabyte;

    public static readonly IReadOnlySet<string> ExtensoesImagem =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".jpg", ".jpeg", ".png", ".gif", ".webp", ".bmp" };

    public static readonly IReadOnlySet<string> ExtensoesAudio =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".ogg", ".mp3", ".wav", ".m4a", ".aac", ".flac", ".wma", ".opus", ".webm" };

    public static bool EhImagemOuAudio(string? nomeArquivo)
    {
        var extensao = Path.GetExtension(nomeArquivo ?? string.Empty);
        return ExtensoesImagem.Contains(extensao) || ExtensoesAudio.Contains(extensao);
    }

    public static long Limite(string? nomeArquivo) =>
        EhImagemOuAudio(nomeArquivo) ? MaximoImagemOuAudioBytes : MaximoDocumentoBytes;

    /// <summary>Mensagem para o usuário quando o arquivo passa do limite; null quando está dentro.</summary>
    public static string? Validar(string? nomeArquivo, long tamanhoBytes)
    {
        var limite = Limite(nomeArquivo);
        if (tamanhoBytes <= limite)
            return null;

        var tipo = EhImagemOuAudio(nomeArquivo) ? "imagens e áudios" : "documentos";
        return $"O arquivo é grande demais para o assistente: o limite para {tipo} é de {limite / Megabyte} MB.";
    }

    /// <summary>Tamanho aproximado, em bytes, do conteúdo de uma string base64.</summary>
    public static long TamanhoBase64(string? base64) =>
        string.IsNullOrEmpty(base64) ? 0 : base64.Length / 4L * 3L;
}
