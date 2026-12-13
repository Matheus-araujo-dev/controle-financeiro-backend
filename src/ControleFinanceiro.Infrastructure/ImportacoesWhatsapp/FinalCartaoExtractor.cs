using System.Text.RegularExpressions;

namespace ControleFinanceiro.Infrastructure.ImportacoesWhatsapp;

/// <summary>
/// Finais de cartão impressos na fatura. Só aceita quatro dígitos precedidos de máscara
/// ("XXXX.XXXX.XXXX.1234", "**** 1234", "•••• 1234") ou de "final 1234": um número qualquer de quatro
/// dígitos (ano, valor) não é final de cartão (SEG-38).
/// </summary>
internal static partial class FinalCartaoExtractor
{
    [GeneratedRegex(@"(?:(?:[X*•●]{4}[ .\-]?){1,3}|\bFINAL:?\s*)(?<digitos>\d{4})(?!\d)", RegexOptions.IgnoreCase)]
    private static partial Regex FinalRegex();

    public static IReadOnlyList<string> Extrair(IEnumerable<string> textos) =>
        textos.SelectMany(t => FinalRegex().Matches(t).Select(m => m.Groups["digitos"].Value))
            .Distinct()
            .Take(20)
            .ToArray();
}
