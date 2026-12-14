using System.Text.RegularExpressions;

namespace ControleFinanceiro.Application.Financeiro.Importacao;

/// <summary>
/// Parser de arquivos OFX (Open Financial Exchange) de fatura de cartão — formato padrão dos bancos brasileiros.
/// Suporta OFX SGML (legado, sem XML declaration) e OFX XML moderno (leitura em <see cref="OfxTransacoesReader"/>).
/// </summary>
public static partial class OfxFaturaParser
{
    // Tipos que representam compra/débito na fatura. PAYMENT (pagamento da fatura anterior) e XFER
    // (transferência) não são despesas e ficam de fora (INT-12). CREDIT é estorno: entra como item
    // negativo, igual aos PDFs dos bancos (R2-IMP-17), salvo quando a descrição é de pagamento.
    private static readonly HashSet<string> TiposDeCompra = ["DEBIT", "CHECK", "ATM", "POS"];
    private const string TipoCredito = "CREDIT";

    [GeneratedRegex(@"<ACCTID>\s*([^<\r\n]+)", RegexOptions.IgnoreCase)]
    private static partial Regex AcctIdRegex();

    [GeneratedRegex(@"(\d{4})\s*$")]
    private static partial Regex QuatroDigitosFinais();

    public static CsvFaturaParser.ParseResult Parse(string conteudo)
    {
        if (string.IsNullOrWhiteSpace(conteudo))
            return new CsvFaturaParser.ParseResult([], "Arquivo OFX vazio.");

        var transacoes = OfxTransacoesReader.Ler(conteudo)
            .Where(t => (TiposDeCompra.Contains(t.TipoTransacao) || t.TipoTransacao == TipoCredito) && t.Valor != 0)
            .ToList();

        // OFX usa sinal negativo para débito. Quando o arquivo segue essa convenção, um lançamento
        // positivo é crédito (estorno), mesmo tipado como DEBIT.
        var debitoNegativo = transacoes.Any(t => TiposDeCompra.Contains(t.TipoTransacao) && t.Valor < 0);

        var itens = new List<CsvFaturaItem>();
        var estornos = 0;
        foreach (var transacao in transacoes)
        {
            var descricao = transacao.Descricao;
            if (string.IsNullOrWhiteSpace(descricao)) continue;

            var valor = transacao.TipoTransacao == TipoCredito
                ? -Math.Abs(transacao.Valor)
                : debitoNegativo ? -transacao.Valor : transacao.Valor;

            // Crédito com descrição de pagamento é o pagamento da fatura anterior mal tipado.
            if (valor < 0 && CsvFaturaParser.EhPagamento(descricao)) continue;
            if (valor < 0) estornos++;

            if (descricao.Length > 100) descricao = descricao[..100];
            var (numero, quantidade) = CsvFaturaParser.LerParcela(descricao);
            itens.Add(new CsvFaturaItem(transacao.Data, descricao, valor, null, numero, quantidade));
        }

        if (itens.Count == 0)
            return new CsvFaturaParser.ParseResult([], "Nenhuma transação de débito encontrada no OFX.");

        var aviso = estornos > 0
            ? $"{estornos} estorno(s) ou crédito(s) mantido(s) com valor negativo. Pagamentos da fatura anterior não entram. Confira antes de confirmar."
            : null;
        return new CsvFaturaParser.ParseResult(itens, aviso, FinaisCartao: LerFinaisCartao(conteudo));
    }

    /// <summary>Final do cartão a partir de <c>&lt;ACCTID&gt;</c> (número mascarado da conta do cartão).</summary>
    internal static IReadOnlyList<string> LerFinaisCartao(string conteudo) =>
        AcctIdRegex().Matches(conteudo)
            .Select(m => QuatroDigitosFinais().Match(m.Groups[1].Value.Trim()))
            .Where(m => m.Success)
            .Select(m => m.Groups[1].Value)
            .Distinct()
            .ToArray();
}
