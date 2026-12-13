using System.Globalization;
using System.Text;

namespace ControleFinanceiro.Application.Financeiro.Importacao;

/// <summary>Funções comuns de leitura de CSV (fatura e extrato bancário).</summary>
internal static class CsvLeitura
{
    /// <summary>Separador mais frequente fora de aspas na linha de cabeçalho: tab, ponto e vírgula ou vírgula.</summary>
    public static char DetectarSeparador(string linha)
    {
        int pontoVirgulas = 0, virgulas = 0, tabs = 0;
        var dentroAspas = false;
        foreach (var c in linha)
        {
            if (c == '"') { dentroAspas = !dentroAspas; continue; }
            if (dentroAspas) continue;
            if (c == ';') pontoVirgulas++;
            else if (c == ',') virgulas++;
            else if (c == '\t') tabs++;
        }

        if (tabs > 0 && tabs >= pontoVirgulas && tabs >= virgulas) return '\t';
        if (pontoVirgulas > 0 && pontoVirgulas >= virgulas) return ';';
        return ',';
    }

    /// <summary>Divide a linha respeitando campos entre aspas duplas (com <c>""</c> como aspas literal).</summary>
    public static string[] SplitLinha(string linha, char sep)
    {
        var resultado = new List<string>();
        var dentroAspas = false;
        var campo = new StringBuilder();

        for (var i = 0; i < linha.Length; i++)
        {
            var c = linha[i];
            if (c == '"')
            {
                if (dentroAspas && i + 1 < linha.Length && linha[i + 1] == '"')
                {
                    campo.Append('"');
                    i++;
                    continue;
                }
                dentroAspas = !dentroAspas;
                continue;
            }
            if (c == sep && !dentroAspas) { resultado.Add(campo.ToString().Trim()); campo.Clear(); continue; }
            campo.Append(c);
        }
        resultado.Add(campo.ToString().Trim());
        return resultado.ToArray();
    }

    /// <summary>Índice da primeira coluna cujo nome (sem acento, minúsculo) contém um dos candidatos; -1 se nenhuma.</summary>
    public static int EncontrarColuna(string[] colunas, IEnumerable<string> candidatos, ISet<int>? jaUsadas = null)
    {
        var normalizados = candidatos.Select(Normalizar).ToArray();
        for (var i = 0; i < colunas.Length; i++)
        {
            if (jaUsadas?.Contains(i) == true) continue;
            var nome = Normalizar(colunas[i]);
            if (normalizados.Any(c => nome.Contains(c, StringComparison.Ordinal)))
                return i;
        }
        return -1;
    }

    public static bool TryParseData(string s, IReadOnlyList<string> formatos, out DateOnly result)
    {
        result = default;
        s = s.Trim();
        foreach (var fmt in formatos)
        {
            if (DateOnly.TryParseExact(s, fmt, CultureInfo.InvariantCulture, DateTimeStyles.None, out result))
                return true;
        }
        return false;
    }

    public static string Normalizar(string texto)
    {
        var decomposto = texto.Trim().Trim('"').ToLowerInvariant().Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposto.Length);
        foreach (var c in decomposto)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                sb.Append(c);
        }
        return sb.ToString().Normalize(NormalizationForm.FormC);
    }
}
