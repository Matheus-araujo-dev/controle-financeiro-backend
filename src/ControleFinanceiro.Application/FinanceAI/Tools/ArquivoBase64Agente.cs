using System.Text.Json.Nodes;

namespace ControleFinanceiro.Application.FinanceAI.Tools;

/// <summary>
/// Arquivo enviado nos argumentos da ferramenta (base64), para o MCP — onde não existe o
/// anexo do chat. O corpo do MCP é limitado a 1 MiB, então o arquivo decodificado fica em
/// ~700 KB; os limites da tela (fatura 20 MB PDF/5 MB texto, extrato 5 MB, anexo 10 MB)
/// continuam valendo nos serviços, e arquivo maior deve ir pela tela/chat.
/// </summary>
internal static class ArquivoBase64Agente
{
    internal const int MaximoBytesDecodificado = 700 * 1024;

    internal sealed record ArquivoTemporario(string Caminho, string Nome) : IDisposable
    {
        public void Dispose()
        {
            try { File.Delete(Caminho); } catch (IOException) { /* temporário: o SO limpa */ }
        }
    }

    /// <summary>
    /// Lê <c>arquivoBase64</c>/<c>nomeArquivo</c> dos argumentos. Devolve (null, null) quando
    /// nenhum arquivo foi enviado nos argumentos (vale o anexo do chat, se houver).
    /// </summary>
    public static (ArquivoTemporario? Arquivo, string? Erro) Ler(JsonNode? input, string nomePadrao)
    {
        var base64 = input?["arquivoBase64"] is JsonValue v && v.TryGetValue<string>(out var texto)
            ? texto.Trim()
            : null;
        if (string.IsNullOrWhiteSpace(base64))
            return (null, null);

        // Aceita data URI (data:application/pdf;base64,...) além do base64 puro.
        var virgula = base64.IndexOf(',', StringComparison.Ordinal);
        if (base64.StartsWith("data:", StringComparison.OrdinalIgnoreCase) && virgula > 0)
            base64 = base64[(virgula + 1)..];

        byte[] bytes;
        try
        {
            bytes = Convert.FromBase64String(base64);
        }
        catch (FormatException)
        {
            return (null, "arquivoBase64 não é um base64 válido.");
        }

        if (bytes.Length == 0)
            return (null, "O arquivo enviado está vazio.");
        if (bytes.Length > MaximoBytesDecodificado)
            return (null, $"Arquivo de {bytes.Length / 1024} KB acima do limite do MCP (~700 KB, pelo corpo de 1 MiB). " +
                          "Envie arquivos maiores pela tela de importação ou como anexo do chat.");

        var nome = input?["nomeArquivo"] is JsonValue n && n.TryGetValue<string>(out var nomeTexto)
            && !string.IsNullOrWhiteSpace(nomeTexto)
            ? Path.GetFileName(nomeTexto.Trim())
            : nomePadrao;
        if (string.IsNullOrWhiteSpace(nome)) nome = nomePadrao;

        var caminho = Path.Combine(Path.GetTempPath(), $"cf-agente-{Guid.NewGuid():N}-{nome}");
        File.WriteAllBytes(caminho, bytes);
        return (new ArquivoTemporario(caminho, nome), null);
    }

    internal const string SchemaArquivo = """
        "arquivoBase64": { "type": "string", "description": "Conteúdo do arquivo em base64 (para o MCP, sem anexo do chat). Limite ~700 KB pelo corpo de 1 MiB; arquivos maiores vão pela tela ou anexo do chat, respeitados os limites da tela." },
        "nomeArquivo": { "type": "string", "description": "Nome do arquivo com extensão (ex.: fatura.pdf, extrato.ofx). Obrigatório com arquivoBase64 para detectar o formato." }
        """;
}
