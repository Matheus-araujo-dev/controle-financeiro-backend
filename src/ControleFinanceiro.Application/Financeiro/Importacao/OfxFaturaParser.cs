namespace ControleFinanceiro.Application.Financeiro.Importacao;

/// <summary>
/// Parser de arquivos OFX (Open Financial Exchange) de fatura de cartão — formato padrão dos bancos brasileiros.
/// Suporta OFX SGML (legado, sem XML declaration) e OFX XML moderno (leitura em <see cref="OfxTransacoesReader"/>).
/// </summary>
public static class OfxFaturaParser
{
    // Tipos que representam compra/débito na fatura. PAYMENT (pagamento da fatura anterior), XFER
    // (transferência) e CREDIT (estorno/crédito) não são despesas e ficam de fora (INT-12).
    private static readonly HashSet<string> TiposDeCompra = ["DEBIT", "CHECK", "ATM", "POS"];

    public static CsvFaturaParser.ParseResult Parse(string conteudo)
    {
        if (string.IsNullOrWhiteSpace(conteudo))
            return new CsvFaturaParser.ParseResult([], "Arquivo OFX vazio.");

        var compras = OfxTransacoesReader.Ler(conteudo)
            .Where(t => TiposDeCompra.Contains(t.TipoTransacao) && t.Valor != 0)
            .ToList();

        // OFX usa sinal negativo para débito. Quando o arquivo segue essa convenção, um lançamento
        // positivo é crédito (estorno/pagamento mal tipado) e não pode virar despesa.
        if (compras.Any(t => t.Valor < 0))
            compras.RemoveAll(t => t.Valor > 0);

        var itens = new List<CsvFaturaItem>();
        foreach (var compra in compras)
        {
            var descricao = compra.Descricao;
            if (string.IsNullOrWhiteSpace(descricao)) continue;
            if (descricao.Length > 100) descricao = descricao[..100];
            itens.Add(new CsvFaturaItem(compra.Data, descricao, Math.Abs(compra.Valor)));
        }

        if (itens.Count == 0)
            return new CsvFaturaParser.ParseResult([], "Nenhuma transação de débito encontrada no OFX.");

        return new CsvFaturaParser.ParseResult(itens, null);
    }
}
