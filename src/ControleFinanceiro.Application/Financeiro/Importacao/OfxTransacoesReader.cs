using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace ControleFinanceiro.Application.Financeiro.Importacao;

/// <summary>Transação lida de um bloco &lt;STMTTRN&gt; de OFX, com o valor no sinal original do arquivo.</summary>
public sealed record OfxTransacao(
    string TipoTransacao,
    DateOnly Data,
    decimal Valor,
    string Descricao,
    string? Documento);

/// <summary>
/// Leitor único de transações OFX (usado pela importação de fatura e pela conciliação bancária).
/// Lê bloco a bloco por regex, sem converter para XML, então aceita OFX 1.x SGML (uma tag por linha,
/// sem fechamento das tags-folha), OFX 2.x XML (indentado ou não) e conteúdo com '&amp;' cru.
/// </summary>
public static partial class OfxTransacoesReader
{
    private static readonly Encoding Utf8Estrito = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    static OfxTransacoesReader()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    // Cada transação termina no fechamento explícito, no início da próxima ou no fim da lista.
    [GeneratedRegex(@"<STMTTRN>(.*?)(?=</STMTTRN>|<STMTTRN>|</BANKTRANLIST>|</CCSTMTRS>|</STMTRS>|\z)",
        RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex StmtTrnRegex();

    [GeneratedRegex(@"CHARSET\s*:\s*(\S+)", RegexOptions.IgnoreCase)]
    private static partial Regex CharsetSgmlRegex();

    [GeneratedRegex(@"<\?xml[^>]*encoding\s*=\s*[""']([^""']+)[""']", RegexOptions.IgnoreCase)]
    private static partial Regex EncodingXmlRegex();

    /// <summary>
    /// Decodifica o arquivo respeitando BOM, cabeçalho SGML <c>CHARSET:1252</c> ou declaração XML de encoding.
    /// Sem indicação, tenta UTF-8 e cai para Windows-1252 (padrão dos bancos brasileiros) se os bytes não forem UTF-8 válido.
    /// </summary>
    public static string Decodificar(byte[] bytes)
    {
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);

        var cabecalho = Encoding.ASCII.GetString(bytes, 0, Math.Min(bytes.Length, 1024));
        var declarado = ResolverEncodingDeclarado(cabecalho);
        if (declarado is not null)
            return declarado.GetString(bytes);

        try
        {
            return Utf8Estrito.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return Encoding.GetEncoding(1252).GetString(bytes);
        }
    }

    public static IReadOnlyList<OfxTransacao> Ler(string conteudo)
    {
        if (string.IsNullOrWhiteSpace(conteudo))
            return [];

        var resultado = new List<OfxTransacao>();
        foreach (Match match in StmtTrnRegex().Matches(conteudo))
        {
            var bloco = match.Groups[1].Value;
            var dtPosted = LerCampo(bloco, "DTPOSTED");
            var trnAmt = LerCampo(bloco, "TRNAMT");
            if (dtPosted is null || trnAmt is null)
                continue;

            if (dtPosted.Length < 8 || !DateOnly.TryParseExact(dtPosted[..8], "yyyyMMdd",
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out var data))
                continue;

            if (!ValorMonetarioParser.TryParse(trnAmt, out var valor))
                continue;

            var descricao = LerCampo(bloco, "MEMO");
            if (string.IsNullOrWhiteSpace(descricao))
                descricao = LerCampo(bloco, "NAME");

            resultado.Add(new OfxTransacao(
                (LerCampo(bloco, "TRNTYPE") ?? string.Empty).ToUpperInvariant(),
                data,
                valor,
                descricao ?? string.Empty,
                LerCampo(bloco, "CHECKNUM")));
        }

        return resultado;
    }

    private static Encoding? ResolverEncodingDeclarado(string cabecalho)
    {
        var xml = EncodingXmlRegex().Match(cabecalho);
        var nome = xml.Success ? xml.Groups[1].Value : null;
        if (nome is null)
        {
            var sgml = CharsetSgmlRegex().Match(cabecalho);
            if (!sgml.Success) return null;
            nome = sgml.Groups[1].Value;
            if (nome.Equals("NONE", StringComparison.OrdinalIgnoreCase)) return null;
            if (int.TryParse(nome, NumberStyles.None, CultureInfo.InvariantCulture, out var codePage))
                return TryGetEncoding(() => Encoding.GetEncoding(codePage));
        }

        return TryGetEncoding(() => Encoding.GetEncoding(nome));
    }

    private static Encoding? TryGetEncoding(Func<Encoding> factory)
    {
        try { return factory(); }
        catch (ArgumentException) { return null; }
        catch (NotSupportedException) { return null; }
    }

    private static string? LerCampo(string bloco, string tag)
    {
        // SGML: o valor vai até a próxima tag ou quebra de linha; XML: até a tag de fechamento.
        var match = Regex.Match(bloco, $@"<{tag}>\s*([^<\r\n]*)", RegexOptions.IgnoreCase);
        if (!match.Success) return null;
        var valor = WebUtility.HtmlDecode(match.Groups[1].Value).Trim();
        return valor.Length == 0 ? null : valor;
    }
}
