using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace ControleFinanceiro.Application.Financeiro.Importacao;

public sealed record CsvFaturaItem(DateOnly DataTransacao, string Descricao, decimal Valor, DateOnly? DataVencimentoFatura = null, int NumeroParcela = 1, int QuantidadeParcelas = 1);

public static partial class CsvFaturaParser
{
    /// <param name="FinaisCartao">Finais de cartão (4 dígitos) encontrados no arquivo, para detectar o cartão (R2-IMP-05).</param>
    /// <param name="ProtegidoPorSenha">O PDF está criptografado e a senha faltou ou não abriu o arquivo.</param>
    public sealed record ParseResult(
        IReadOnlyList<CsvFaturaItem> Itens,
        string? AvisoFormato, decimal? TotalDocumento = null,
        IReadOnlyList<string>? FinaisCartao = null,
        bool ProtegidoPorSenha = false,
        // Leitura parcial (R2-IMP-14): os itens lidos não fecham com o total impresso. DiferencaTotal é
        // quanto falta (positivo) ou sobra (negativo) em relação ao total do documento.
        bool LeituraParcial = false,
        decimal? DiferencaTotal = null);

    private static readonly string[] DateFormats =
        ["yyyy-MM-dd", "dd/MM/yyyy", "dd/MM/yy", "MM/dd/yyyy", "d/M/yyyy", "d/M/yy"];

    // Arquivo em formato americano: mês antes do dia (R2-IMP-17).
    private static readonly string[] DateFormatsUs =
        ["yyyy-MM-dd", "MM/dd/yyyy", "MM/dd/yy", "M/d/yyyy", "M/d/yy"];

    private static readonly string[] ColunasData = ["data", "date", "data da compra", "data transacao"];
    private static readonly string[] ColunasDescricao = ["titulo", "título", "descricao", "descrição", "historico", "histórico", "estabelecimento", "description", "memo", "transaction", "lancamento"];
    private static readonly string[] ColunasValor = ["valor", "value", "amount", "vlr", "valor (em r$)", "debit"];

    /// <summary>Linhas examinadas à procura do cabeçalho: exportações de banco trazem título e titular antes dele.</summary>
    internal const int LinhasDeCabecalho = 15;

    [GeneratedRegex(@"^(\d{1,2})/(\d{1,2})/\d{2,4}$")]
    private static partial Regex DataComBarras();

    [GeneratedRegex(@"(?:[\s\-–]|^)(?:PARCELA|PARC\.?|PC\.?)\s*(\d{1,2})\s*(?:/|DE)\s*(\d{1,3})\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex ParcelaNomeada();

    [GeneratedRegex(@"[\s\-–](\d{1,2})/(\d{1,3})\s*$")]
    private static partial Regex ParcelaNumerica();

    // Pagamento da fatura anterior: crédito que não é estorno de compra. "PAGTO*LOJA" é intermediador.
    [GeneratedRegex(@"^(?:PAGAMENTO\s+(?:RECEBIDO|EFETUADO|DE\s+FATURA|DA\s+FATURA|FATURA|EM\s)|PAGAMENTO$|PAGTO\b(?!\s*\*)|PGTO\.?\s+(?:FATURA|DEBITO)|PAYMENT\b)", RegexOptions.IgnoreCase)]
    private static partial Regex DescricaoDePagamento();

    public static ParseResult Parse(string conteudo)
    {
        var linhas = conteudo
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Trim())
            .Where(l => l.Length > 0)
            .ToList();

        if (linhas.Count < 2)
            return new ParseResult([], "Arquivo CSV vazio ou sem dados.");

        // O cabeçalho pode não ser a primeira linha: procura, nas primeiras, a que nomeia as três colunas.
        var indiceCabecalho = 0;
        int idxData = -1, idxDescricao = -1, idxValor = -1;
        var sep = DetectarSeparador(linhas[0]);
        for (var i = 0; i < Math.Min(LinhasDeCabecalho, linhas.Count - 1); i++)
        {
            var separador = DetectarSeparador(linhas[i]);
            var candidatas = SplitLinha(linhas[i], separador);
            var data = EncontrarColuna(candidatas, ColunasData);
            var descricao = EncontrarColuna(candidatas, ColunasDescricao);
            var valor = EncontrarColuna(candidatas, ColunasValor);
            if (data < 0 || descricao < 0 || valor < 0 || data == descricao || data == valor || descricao == valor) continue;
            (indiceCabecalho, sep, idxData, idxDescricao, idxValor) = (i, separador, data, descricao, valor);
            break;
        }

        string? aviso = null;

        // Fallback: tenta posição convencional se não encontrou pelo nome
        if (idxData < 0)
        {
            var colunas = SplitLinha(linhas[0], sep);
            idxData = EncontrarColuna(colunas, ColunasData);
            idxDescricao = EncontrarColuna(colunas, ColunasDescricao);
            idxValor = EncontrarColuna(colunas, ColunasValor);
            if (colunas.Length < 3)
                return new ParseResult([], "Não foi possível identificar as colunas de data, descrição e valor no CSV.");

            idxData = idxData < 0 ? 0 : idxData;
            idxDescricao = idxDescricao < 0 ? colunas.Length - 2 : idxDescricao;
            idxValor = idxValor < 0 ? colunas.Length - 1 : idxValor;
            aviso = "Formato não reconhecido. Colunas detectadas por posição (data=1ª, descrição=penúltima, valor=última).";
        }

        var brutas = new List<(string Data, string Descricao, string Valor)>();
        foreach (var linha in linhas.Skip(indiceCabecalho + 1))
        {
            var campos = SplitLinha(linha, sep);
            if (campos.Length <= Math.Max(idxData, Math.Max(idxDescricao, idxValor)))
                continue;

            brutas.Add((campos[idxData].Trim().Trim('"'), campos[idxDescricao].Trim().Trim('"'), campos[idxValor].Trim().Trim('"')));
        }

        var formatos = FormatoAmericano(brutas.Select(b => b.Data)) ? DateFormatsUs : DateFormats;
        var lidas = new List<(DateOnly Data, string Descricao, decimal Valor, bool Pagamento)>();
        foreach (var (dataStr, descStr, valorStr) in brutas)
        {
            if (!CsvLeitura.TryParseData(dataStr, formatos, out var data)) continue;
            if (!TryParseValor(valorStr, out var valor)) continue;
            if (string.IsNullOrWhiteSpace(descStr)) continue;

            lidas.Add((data, descStr, valor, EhPagamento(descStr)));
        }

        // Convenção de sinal do arquivo (R2-IMP-17): quando a maioria das linhas é negativa, o banco
        // exporta compra como débito negativo; o sinal é invertido para compra positiva e estorno negativo.
        var compras = lidas.Where(l => !l.Pagamento).ToList();
        var inverter = compras.Count(l => l.Valor < 0) > compras.Count(l => l.Valor > 0);

        var itens = new List<CsvFaturaItem>();
        var estornos = 0;
        foreach (var (data, descricao, bruto, pagamento) in lidas)
        {
            var valor = inverter ? -bruto : bruto;
            // Pagamento da fatura anterior é crédito, mas não é estorno de compra.
            if (pagamento && valor < 0) continue;
            if (valor < 0) estornos++;

            var (numero, quantidade) = LerParcela(descricao);
            itens.Add(new CsvFaturaItem(data, NormalizarDescricao(descricao), valor, null, numero, quantidade));
        }

        if (itens.Count > 0)
        {
            if (ReferenceEquals(formatos, DateFormatsUs))
                aviso = Juntar(aviso, "Datas lidas no formato mês/dia/ano.");
            if (inverter)
                aviso = Juntar(aviso, "O arquivo traz as compras com sinal negativo; os sinais foram invertidos.");
            if (estornos > 0)
                aviso = Juntar(aviso, $"{estornos} estorno(s) ou crédito(s) mantido(s) com valor negativo. Confira antes de confirmar.");
        }

        return new ParseResult(itens, aviso);
    }

    /// <summary>
    /// Parcela lida do fim da descrição: "Parcela 3/10", "Parc. 3/10", "Pc. 3/10", "parcela 3 de 10"
    /// ou só "3/10". O formato numérico puro só vale quando é uma parcela possível (1 ≤ N ≤ M, M ≥ 2):
    /// "05/03" é dia e mês.
    /// </summary>
    public static (int Numero, int Quantidade) LerParcela(string descricao)
    {
        var match = ParcelaNomeada().Match(descricao);
        if (!match.Success) match = ParcelaNumerica().Match(descricao);
        if (!match.Success) return (1, 1);
        var numero = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
        var quantidade = int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
        return numero >= 1 && quantidade >= 2 && numero <= quantidade && quantidade <= 120 ? (numero, quantidade) : (1, 1);
    }

    public static bool EhPagamento(string descricao) =>
        DescricaoDePagamento().IsMatch(CsvLeitura.Normalizar(descricao));

    public static string GerarChave(CsvFaturaItem item) =>
        Convert.ToHexString(
            SHA256.HashData(
                Encoding.UTF8.GetBytes(
                    $"{item.DataTransacao:yyyy-MM-dd}|{item.Descricao.ToUpperInvariant()}|{item.Valor:F2}" +
                    (item.DataVencimentoFatura is { } vencimento ? $"|FATURA:{vencimento:yyyy-MM-dd}|PARCELA:{item.NumeroParcela}/{item.QuantidadeParcelas}" : ""))))
        [..16];

    // ─── Helpers ─────────────────────────────────────────────────────────────

    private static char DetectarSeparador(string linha) => CsvLeitura.DetectarSeparador(linha);

    private static string[] SplitLinha(string linha, char sep) => CsvLeitura.SplitLinha(linha, sep);

    private static int EncontrarColuna(string[] colunas, string[] candidatos) => CsvLeitura.EncontrarColuna(colunas, candidatos);

    private static bool TryParseValor(string s, out decimal result)
        => ValorMonetarioParser.TryParse(s, out result) && result != 0;

    private static string Juntar(string? aviso, string novo) => aviso is null ? novo : $"{aviso} {novo}";

    /// <summary>
    /// "13/01/2026" só existe como dia/mês; "01/13/2026" só como mês/dia. O arquivo é americano quando
    /// alguma data só faz sentido como mês/dia e nenhuma só faz sentido como dia/mês.
    /// </summary>
    private static bool FormatoAmericano(IEnumerable<string> datas)
    {
        var soMesDia = false;
        foreach (var data in datas)
        {
            var match = DataComBarras().Match(data.Trim());
            if (!match.Success) continue;
            var primeiro = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
            var segundo = int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
            if (primeiro > 12) return false;
            if (segundo > 12) soMesDia = true;
        }

        return soMesDia;
    }

    private static string NormalizarDescricao(string s)
    {
        var normalizado = s.Trim();
        return normalizado.Length > 100 ? normalizado[..100] : normalizado;
    }
}
