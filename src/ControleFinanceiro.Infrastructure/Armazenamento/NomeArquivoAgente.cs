namespace ControleFinanceiro.Infrastructure.Armazenamento;

/// <summary>
/// Nome e link dos arquivos gerados pelo agente. O link de download é anônimo (precisa abrir no
/// WhatsApp e em clientes MCP), então o acesso depende do par exato {fileId aleatório}/{nome}.
/// </summary>
public static class NomeArquivoAgente
{
    private const int TamanhoMaximoNome = 150;

    public static string Url(Guid fileId, string nome) =>
        $"/api/v1/agente/arquivos/{fileId:D}/{Uri.EscapeDataString(nome)}";

    public static bool TentarLerUrl(string url, out Guid fileId, out string nome)
    {
        nome = string.Empty;
        fileId = Guid.Empty;
        var partes = url.Split('/');
        if (partes.Length < 6
            || !Guid.TryParseExact(partes[^2], "D", out fileId)
            || NomeSeguro(Uri.UnescapeDataString(partes[^1])) is not { } valido)
        {
            return false;
        }

        nome = valido;
        return true;
    }

    /// <summary>Nomes vêm de títulos escolhidos pela LLM: troca o que não é seguro em vez de falhar.</summary>
    public static string Higienizar(string? nomeArquivo)
    {
        var invalidos = Path.GetInvalidFileNameChars();
        var limpo = new string((nomeArquivo ?? string.Empty).Trim()
            .Select(c => c is '*' or '?' or '/' or '\\' or ':' or '%' || Array.IndexOf(invalidos, c) >= 0 ? '-' : c)
            .ToArray());
        if (limpo.Length > TamanhoMaximoNome)
            limpo = limpo[^TamanhoMaximoNome..];

        return NomeSeguro(limpo) ?? "arquivo";
    }

    /// <summary>Aceita apenas um nome simples: sem diretórios, curingas ou caracteres inválidos.</summary>
    public static string? NomeSeguro(string? nomeArquivo)
    {
        if (string.IsNullOrWhiteSpace(nomeArquivo) || nomeArquivo.Length > TamanhoMaximoNome)
            return null;

        var nome = nomeArquivo.Trim();
        if (nome is "." or ".."
            || nome != Path.GetFileName(nome)
            || nome.IndexOfAny(['*', '?', '/', '\\', ':', '\0']) >= 0
            || nome.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            return null;
        }

        return nome;
    }
}
