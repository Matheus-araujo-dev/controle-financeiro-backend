namespace ControleFinanceiro.Infrastructure.FinanceAI;

/// <summary>
/// Trecho do corpo de erro de um provedor externo que pode ir para o log. O
/// corpo inteiro não entra: provedores ecoam a requisição (prompt, dados da
/// família) e, com URL configurada pelo usuário, o destino responde o que quiser.
/// </summary>
internal static class CorpoErroProvedor
{
    public const int LimiteCaracteres = 500;

    public static string Resumir(string? corpo)
    {
        if (string.IsNullOrWhiteSpace(corpo))
            return "(sem corpo)";

        // Uma linha por erro: quebra de linha no corpo permitiria forjar entradas de log.
        var texto = corpo.ReplaceLineEndings(" ").Trim();
        return texto.Length <= LimiteCaracteres
            ? texto
            : $"{texto[..LimiteCaracteres]}… [cortado; {corpo.Length} caracteres no total]";
    }
}
