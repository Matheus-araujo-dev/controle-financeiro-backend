using System.Text;
using ControleFinanceiro.Application.Financeiro.Importacao;

namespace ControleFinanceiro.Application.Conciliacao;

public sealed record TransacaoExtratoCsv(DateOnly Data, string Descricao, decimal Valor, string? Documento);

public sealed record ExtratoCsvLido(IReadOnlyList<TransacaoExtratoCsv> Transacoes, int LinhasIgnoradas);

/// <summary>
/// Leitor de CSV de extrato bancário (LOG-09). As colunas são identificadas pelo cabeçalho (data,
/// descrição/histórico, valor ou crédito/débito, documento), em qualquer ordem e com separador
/// <c>;</c>, <c>,</c> ou tab; campos entre aspas são respeitados. Sem cabeçalho reconhecível, usa a
/// ordem <c>data;descricao;valor;documento</c>. Linhas não vazias que não viram transação são contadas.
/// </summary>
public static class ExtratoCsvReader
{
    public const string FormatoAceito =
        "CSV com cabeçalho e colunas de data (dd/mm/aaaa ou aaaa-mm-dd), descrição/histórico e valor "
        + "(negativo para débito) ou colunas separadas de crédito e débito; documento é opcional. "
        + "Separador ponto e vírgula, vírgula ou tab. Sem cabeçalho, a ordem esperada é data;descricao;valor;documento.";

    private static readonly string[] FormatosData = ["dd/MM/yyyy", "d/M/yyyy", "yyyy-MM-dd", "dd/MM/yy", "dd-MM-yyyy", "dd.MM.yyyy"];

    private static readonly string[] NomesData = ["data", "date", "dt "];
    private static readonly string[] NomesDescricao = ["descricao", "historico", "lancamento", "description", "memo", "estabelecimento", "detalhe"];
    private static readonly string[] NomesValor = ["valor", "value", "amount", "vlr", "quantia"];
    private static readonly string[] NomesCredito = ["credito", "credit", "entrada"];
    private static readonly string[] NomesDebito = ["debito", "debit", "saida"];
    private static readonly string[] NomesDocumento = ["documento", "doc", "n°", "nº", "numero", "id"];

    public static ExtratoCsvLido Ler(byte[] conteudo) => Ler(Decodificar(conteudo));

    public static ExtratoCsvLido Ler(string conteudo)
    {
        var linhas = conteudo
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Trim().TrimStart('﻿'))
            .Where(l => l.Length > 0 && l.Replace(";", "").Replace(",", "").Replace("\t", "").Trim().Length > 0)
            .ToList();
        if (linhas.Count == 0)
            return new ExtratoCsvLido([], 0);

        var sep = CsvLeitura.DetectarSeparador(linhas[0]);
        var cabecalho = CsvLeitura.SplitLinha(linhas[0], sep);
        var colunas = MapearColunas(cabecalho);
        var dados = linhas.Skip(1);
        if (colunas is null)
        {
            // Sem cabeçalho reconhecível: ordem padrão, e a primeira linha também é dado se for transação.
            colunas = new Colunas(0, 1, 2, -1, -1, 3);
            dados = linhas;
        }

        var transacoes = new List<TransacaoExtratoCsv>();
        var ignoradas = 0;
        var primeira = colunas.EhPadrao;
        foreach (var linha in dados)
        {
            var campos = CsvLeitura.SplitLinha(linha, sep);
            if (TryLerTransacao(campos, colunas, out var transacao))
                transacoes.Add(transacao);
            else if (!primeira)
                ignoradas++;
            primeira = false;
        }

        return new ExtratoCsvLido(transacoes, ignoradas);
    }

    private static bool TryLerTransacao(string[] campos, Colunas c, out TransacaoExtratoCsv transacao)
    {
        transacao = null!;
        if (!CsvLeitura.TryParseData(Campo(campos, c.Data), FormatosData, out var data))
            return false;

        decimal valor;
        if (c.Valor >= 0)
        {
            if (!ValorMonetarioParser.TryParse(Campo(campos, c.Valor), out valor))
                return false;
        }
        else
        {
            var temCredito = ValorMonetarioParser.TryParse(Campo(campos, c.Credito), out var credito);
            var temDebito = ValorMonetarioParser.TryParse(Campo(campos, c.Debito), out var debito);
            if (!temCredito && !temDebito)
                return false;
            valor = (temCredito ? Math.Abs(credito) : 0m) - (temDebito ? Math.Abs(debito) : 0m);
        }

        var documento = Campo(campos, c.Documento);
        transacao = new TransacaoExtratoCsv(
            data,
            Campo(campos, c.Descricao),
            valor,
            string.IsNullOrWhiteSpace(documento) ? null : documento);
        return true;
    }

    private static string Campo(string[] campos, int indice) =>
        indice >= 0 && indice < campos.Length ? campos[indice].Trim() : string.Empty;

    private static Colunas? MapearColunas(string[] cabecalho)
    {
        var usadas = new HashSet<int>();
        int Achar(string[] nomes)
        {
            var i = CsvLeitura.EncontrarColuna(cabecalho, nomes, usadas);
            if (i >= 0) usadas.Add(i);
            return i;
        }

        var data = Achar(NomesData);
        var valor = Achar(NomesValor);
        var credito = valor < 0 ? Achar(NomesCredito) : -1;
        var debito = valor < 0 ? Achar(NomesDebito) : -1;
        var descricao = Achar(NomesDescricao);
        var documento = Achar(NomesDocumento);

        if (data < 0 || (valor < 0 && credito < 0 && debito < 0))
            return null;

        return new Colunas(data, descricao, valor, credito, debito, documento);
    }

    private static string Decodificar(byte[] bytes)
    {
        try
        {
            return new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            // Exportações de banco costumam vir em Latin-1/Windows-1252.
            return Encoding.Latin1.GetString(bytes);
        }
    }

    private sealed record Colunas(int Data, int Descricao, int Valor, int Credito, int Debito, int Documento)
    {
        public bool EhPadrao => this == new Colunas(0, 1, 2, -1, -1, 3);
    }
}
