using System.Globalization;
using System.Text;

namespace ControleFinanceiro.Application.FinanceAI.Agente.Referencias;

/// <summary>
/// Pontuação de semelhança entre o termo que a LLM/usuário escreveu e o nome
/// cadastrado. Ignora acentos, caixa e pontuação; tolera erros de digitação.
/// </summary>
public static class CorrespondenciaTexto
{
    public static string Normalizar(string? texto)
    {
        if (string.IsNullOrWhiteSpace(texto))
            return string.Empty;

        var decomposto = texto.Trim().Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposto.Length);
        var ultimoEspaco = false;

        foreach (var c in decomposto)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark)
                continue;

            if (char.IsLetterOrDigit(c))
            {
                sb.Append(char.ToLowerInvariant(c));
                ultimoEspaco = false;
            }
            else if (!ultimoEspaco && sb.Length > 0)
            {
                sb.Append(' ');
                ultimoEspaco = true;
            }
        }

        return sb.ToString().TrimEnd();
    }

    /// <summary>Retorna 0..1. 1 = igual após normalização.</summary>
    public static double Pontuar(string termo, string candidato)
    {
        var t = Normalizar(termo);
        var c = Normalizar(candidato);

        if (t.Length == 0 || c.Length == 0)
            return 0;

        if (t == c)
            return 1;

        if (t.Replace(" ", string.Empty, StringComparison.Ordinal) == c.Replace(" ", string.Empty, StringComparison.Ordinal))
            return 0.97;

        var tokensTermo = t.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var tokensCandidato = c.Split(' ', StringSplitOptions.RemoveEmptyEntries);

        // Números diferenciam cadastros ("Fase 3" × "Fase 4", "final 1234" × "final 5678"):
        // um número do termo que não existe no nome nunca é "erro de digitação".
        var numerosDivergem = tokensTermo.Any(tt => tt.All(char.IsDigit) && !tokensCandidato.Contains(tt));
        return numerosDivergem ? Math.Min(PontuarTokens(t, c, tokensTermo, tokensCandidato), LimiteNumeroDivergente)
            : PontuarTokens(t, c, tokensTermo, tokensCandidato);
    }

    /// <summary>Nota máxima quando um número do termo não aparece no nome: fica como sugestão, nunca como match.</summary>
    public const double LimiteNumeroDivergente = 0.6;

    private static double PontuarTokens(string t, string c, string[] tokensTermo, string[] tokensCandidato)
    {
        // Todas as palavras do termo aparecem no nome (ex.: "nubank" → "Conta Nubank").
        if (tokensTermo.All(tt => tokensCandidato.Contains(tt)))
            return c.StartsWith(t, StringComparison.Ordinal) ? 0.9 : 0.86;

        if (c.Contains(t, StringComparison.Ordinal))
            return 0.8;

        var similaridadeTotal = Similaridade(t, c);
        var similaridadeTokens = tokensTermo.Average(tt => tokensCandidato.Max(tc => Similaridade(tt, tc)));
        return Math.Max(similaridadeTotal, similaridadeTokens * 0.9);
    }

    public static double Similaridade(string a, string b)
    {
        if (a.Length == 0 && b.Length == 0)
            return 1;

        var distancia = Levenshtein(a, b);
        return 1d - (double)distancia / Math.Max(a.Length, b.Length);
    }

    private static int Levenshtein(string a, string b)
    {
        var anterior = new int[b.Length + 1];
        var atual = new int[b.Length + 1];

        for (var j = 0; j <= b.Length; j++)
            anterior[j] = j;

        for (var i = 1; i <= a.Length; i++)
        {
            atual[0] = i;
            for (var j = 1; j <= b.Length; j++)
            {
                var custo = a[i - 1] == b[j - 1] ? 0 : 1;
                atual[j] = Math.Min(Math.Min(atual[j - 1] + 1, anterior[j] + 1), anterior[j - 1] + custo);
            }

            (anterior, atual) = (atual, anterior);
        }

        return anterior[b.Length];
    }
}
