using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace ControleFinanceiro.Application.Conciliacao;

public sealed record CompraComparavel(Guid Id, DateOnly Data, string Descricao, decimal Valor, int NumeroParcela, int QuantidadeParcelas);
public sealed record CorrespondenciaFatura(Guid ContaId, decimal Diferenca, int Pontos, string Motivo, bool CorrespondenciaClara,
    bool ParcelamentoDivergente = false);

public static partial class EstabelecimentoKey
{
    // Prefixo do intermediador de pagamento ("PAG*", "MP*"...): não identifica o estabelecimento.
    [GeneratedRegex(@"^\s*(?:PAG|PAGTO|PAGSEGURO|MERCPAGO|MERCADOPAGO|MP|COMPRA|DEB|PGTO)\s*\*\s*", RegexOptions.IgnoreCase)]
    internal static partial Regex PrefixoGateway();

    // "Parcela 3/10", "Parc. 3/10", "Pc. 3/10", "parcela 3 de 10" no fim da descrição.
    [GeneratedRegex(@"[\s\-–]*\b(?:PARCELA|PARC\.?|PC\.?)\s*\d{1,2}\s*(?:/|DE)\s*\d{1,3}\s*$", RegexOptions.IgnoreCase)]
    internal static partial Regex SufixoParcelaNomeado();

    [GeneratedRegex(@"(?:JAN|FEV|MAR|ABR|MAI|JUN|JUL|AGO|SET|OUT|NOV|DEZ)\s*\d{2,4}\s*$")]
    private static partial Regex SufixoMes();

    [GeneratedRegex(@"\s*\d{1,2}/\d{1,3}\s*$")]
    private static partial Regex SufixoParcelaNumerico();

    [GeneratedRegex(@"[^A-Z0-9]+")]
    private static partial Regex NaoAlfanumerico();

    /// <summary>
    /// Chave do estabelecimento: sem acento, maiúscula, sem prefixo de intermediador ("PAG*LOJA" e
    /// "LOJA" são o mesmo lugar), sem sufixo de mês de cobrança e sem sufixo de parcela em qualquer
    /// dos formatos dos bancos (R2-IMP-07/10).
    /// </summary>
    public static string Normalizar(string descricao)
    {
        var text = SemAcentoMaiusculo(descricao);
        var semPrefixo = PrefixoGateway().Replace(text, "");
        if (NaoAlfanumerico().Replace(semPrefixo, "").Length > 0) text = semPrefixo;
        text = SufixoParcelaNomeado().Replace(text, "");
        text = SufixoMes().Replace(text, "");
        text = SufixoParcelaNumerico().Replace(text, "");
        return NaoAlfanumerico().Replace(text, " ").Trim();
    }

    /// <summary>
    /// Chave como era calculada antes da rodada 2 (com o prefixo do intermediador e "PARCELA" no
    /// texto). Memórias gravadas com ela continuam sendo encontradas e são regravadas com a chave
    /// nova quando o usuário confirma de novo.
    /// </summary>
    public static string NormalizarLegado(string descricao)
    {
        var text = SemAcentoMaiusculo(descricao);
        text = SufixoMes().Replace(text, "");
        text = SufixoParcelaNumerico().Replace(text, "");
        return NaoAlfanumerico().Replace(text, " ").Trim();
    }

    private static string SemAcentoMaiusculo(string descricao)
    {
        var text = descricao.Normalize(NormalizationForm.FormD);
        return new string(text.Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark).ToArray()).ToUpperInvariant();
    }
}

public static class FaturaMatching
{
    public static IReadOnlyList<CorrespondenciaFatura> Encontrar(CompraComparavel item, IEnumerable<CompraComparavel> contas,
        string? descricaoAprendida = null, decimal tolerancia = 0.05m)
    {
        if (tolerancia < 0 || tolerancia > 1m) throw new ArgumentOutOfRangeException(nameof(tolerancia));
        var original = EstabelecimentoKey.Normalizar(item.Descricao);
        var alias = string.IsNullOrWhiteSpace(descricaoAprendida) ? null : EstabelecimentoKey.Normalizar(descricaoAprendida);
        var candidates = new List<CorrespondenciaFatura>();
        foreach (var conta in contas)
        {
            var difference = item.Valor - conta.Valor;
            var days = Math.Abs(item.Data.DayNumber - conta.Data.DayNumber);
            if (Math.Sign(item.Valor) != Math.Sign(conta.Valor) || Math.Abs(difference) > tolerancia) continue;
            var parcelaDivergente = item.NumeroParcela != conta.NumeroParcela || item.QuantidadeParcelas != conta.QuantidadeParcelas;
            var name = EstabelecimentoKey.Normalizar(conta.Descricao);
            var identified = MesmoEstabelecimento(original, name) || (alias is not null && MesmoEstabelecimento(alias, name));
            var dataProxima = days <= 3;
            var parcelaExata = !parcelaDivergente && item.NumeroParcela > 1 && difference == 0 && identified;
            // Parcela em andamento com data original distante só é candidata pela identidade. Com
            // parcelamento diferente (compra lançada 1/1 que o banco parcelou, ou extrato sem
            // parcela) a data próxima ou a identidade ainda é exigida — e a escolha é sempre humana.
            if (!dataProxima && !identified) continue;
            if (!dataProxima && !parcelaDivergente && item.NumeroParcela <= 1) continue;
            var points = (difference == 0 ? 40 : 35) + (days == 0 ? 30 : dataProxima ? 20 : 0) + (identified ? 30 : 0)
                + (parcelaExata && !dataProxima ? 15 : 0) - (parcelaDivergente ? 25 : 0);
            var reason = (difference == 0 ? "Mesmo valor" : "Diferença de centavos") +
                (days == 0 ? ", mesma data" : dataProxima ? ", data próxima" : ", data original divergente") +
                (identified ? ", estabelecimento reconhecido" : ", conferir estabelecimento") +
                (parcelaExata && !dataProxima ? ", parcela com valor exato" : "") +
                (parcelaDivergente
                    ? $", parcelamento diferente (sistema {conta.NumeroParcela}/{conta.QuantidadeParcelas}, fatura {item.NumeroParcela}/{item.QuantidadeParcelas}): conferir"
                    : "");
            // R2-IMP-19: sem identidade, só a mesma data pré-seleciona; parcelamento diferente nunca.
            candidates.Add(new(conta.Id, difference, points, reason, !parcelaDivergente && (identified || days == 0), parcelaDivergente));
        }
        // A correspondência é apenas uma sugestão. Empate ou candidatos concorrentes exigem escolha humana.
        var clearCount = candidates.Count(c => c.CorrespondenciaClara);
        return candidates.OrderByDescending(c => c.Pontos).ThenBy(c => c.ContaId)
            .Select(c => c with { CorrespondenciaClara = c.CorrespondenciaClara && clearCount == 1 }).ToArray();
    }

    /// <summary>
    /// Identidade do estabelecimento por similaridade (R2-IMP-19), além da igualdade da chave: o nome
    /// menor aparece inteiro, em fronteira de palavra, dentro do maior e cobre ao menos metade dele
    /// ("UBER" x "UBER TRIP"), ou as palavras coincidem em boa parte. "LOJA" x "OUTRA LOJA" não passa.
    /// </summary>
    internal static bool MesmoEstabelecimento(string a, string b)
    {
        if (a.Length == 0 || b.Length == 0) return false;
        if (a == b) return true;
        var (menor, maior) = a.Length <= b.Length ? (a, b) : (b, a);
        var menorCompacto = menor.Replace(" ", "");
        var maiorCompacto = maior.Replace(" ", "");
        if (menorCompacto == maiorCompacto) return true;
        if (menorCompacto.Length >= 4 && menorCompacto.Length * 2 >= maiorCompacto.Length
            && $" {maior} ".Contains($" {menor} ", StringComparison.Ordinal)) return true;
        var tokensA = a.Split(' ').Where(t => t.Length >= 2).ToHashSet();
        var tokensB = b.Split(' ').Where(t => t.Length >= 2).ToHashSet();
        if (tokensA.Count < 2 || tokensB.Count < 2) return false;
        var comuns = tokensA.Intersect(tokensB).Count();
        return comuns >= 2 && comuns * 10 >= tokensA.Union(tokensB).Count() * 6;
    }
}
