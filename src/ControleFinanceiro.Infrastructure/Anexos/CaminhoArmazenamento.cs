namespace ControleFinanceiro.Infrastructure.Anexos;

/// <summary>
/// Resolve caminhos de arquivos guardados no disco da aplicação garantindo que o resultado
/// fique dentro da raiz (sem "..", caminho absoluto de fora ou nome vazio). Usado pelos
/// storages de anexos e de importações e pelo extrator de documentos (SEG-38).
/// </summary>
internal static class CaminhoArmazenamento
{
    public static string ResolverDentroDaRaiz(string raiz, string caminho, string mensagemErro)
    {
        var raizNormalizada = Path.GetFullPath(raiz).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var absoluto = Path.GetFullPath(Path.Combine(raizNormalizada, caminho.Replace('/', Path.DirectorySeparatorChar)));
        if (!absoluto.StartsWith(raizNormalizada, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(mensagemErro);
        }

        return absoluto;
    }

    /// <summary>Troca caracteres inválidos (inclusive separadores) e nunca devolve vazio, "." ou "..".</summary>
    public static string NomeSeguro(string? nomeArquivo, IReadOnlyCollection<char> caracteresInvalidos, string padrao)
    {
        var nome = (nomeArquivo ?? string.Empty).Trim();
        var saneado = new string(nome.Select(c => caracteresInvalidos.Contains(c) ? '_' : c).ToArray()).Trim();
        return string.IsNullOrWhiteSpace(saneado) || saneado.Trim('.').Length == 0 ? padrao : saneado;
    }
}
