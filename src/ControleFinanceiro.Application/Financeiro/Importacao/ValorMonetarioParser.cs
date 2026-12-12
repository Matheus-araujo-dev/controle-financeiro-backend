using System.Globalization;

namespace ControleFinanceiro.Application.Financeiro.Importacao;

/// <summary>
/// Leitura de valores monetários vindos de arquivos (CSV, OFX, PDF, texto extraído) que podem
/// estar em pt-BR ("1.234,56") ou en-US ("1,234.56" / "1234.56"). Ponto único para os parsers
/// de importação: não duplicar esta regra.
/// </summary>
public static class ValorMonetarioParser
{
    public static bool TryParse(string? texto, out decimal valor)
    {
        valor = 0;
        if (string.IsNullOrWhiteSpace(texto))
            return false;

        var s = texto.Trim().Replace("R$", "").Replace(" ", "");
        if (s.Length == 0)
            return false;

        // O formato é decidido pelo último separador, não pela cultura: em pt-BR o ponto é
        // milhar e o parser do .NET aceita grupos de qualquer tamanho, então "35.90" virava 3590.
        var ultimo = s.LastIndexOfAny(['.', ',']);
        string normalizado;
        if (ultimo < 0)
        {
            normalizado = s;
        }
        else
        {
            var separador = s[ultimo];
            var outro = separador == '.' ? ',' : '.';
            var digitosDepois = s.Length - ultimo - 1;
            var repetido = s.IndexOf(separador) != ultimo;
            var soMilhar = repetido || (digitosDepois == 3 && !s.Contains(outro));

            normalizado = soMilhar
                ? s.Replace(".", "").Replace(",", "")
                : string.Concat(s[..ultimo].Replace(".", "").Replace(",", ""), ".", s[(ultimo + 1)..]);
        }

        return decimal.TryParse(
            normalizado,
            NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture,
            out valor);
    }
}
