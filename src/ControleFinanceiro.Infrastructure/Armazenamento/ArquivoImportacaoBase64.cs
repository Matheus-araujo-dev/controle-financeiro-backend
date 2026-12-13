namespace ControleFinanceiro.Infrastructure.Armazenamento;

/// <summary>Validação do arquivo em base64 do webhook, comum ao armazenamento local e ao do banco.</summary>
internal static class ArquivoImportacaoBase64
{
    public static byte[] Decodificar(string arquivoBase64, int limiteBytes)
    {
        // Confere o tamanho antes de decodificar: 4 caracteres de base64 viram 3 bytes.
        if ((long)arquivoBase64.Length / 4 * 3 > limiteBytes + 3L)
            throw new ArgumentException("Arquivo excede o limite de 10 MB.", nameof(arquivoBase64));

        byte[] conteudo;
        try
        {
            conteudo = Convert.FromBase64String(arquivoBase64);
        }
        catch (FormatException exception)
        {
            throw new ArgumentException("Arquivo base64 inválido.", nameof(arquivoBase64), exception);
        }

        if (conteudo.Length == 0) throw new ArgumentException("Arquivo vazio não é permitido.", nameof(arquivoBase64));
        if (conteudo.Length > limiteBytes) throw new ArgumentException("Arquivo excede o limite de 10 MB.", nameof(arquivoBase64));
        return conteudo;
    }
}
