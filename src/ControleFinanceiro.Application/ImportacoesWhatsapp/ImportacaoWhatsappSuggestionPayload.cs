using ControleFinanceiro.Application.Financeiro.Importacao;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ControleFinanceiro.Application.ImportacoesWhatsapp;

public sealed partial record ImportacaoWhatsappSuggestionPayload(
    string? Descricao,
    decimal? Valor,
    DateOnly? DataIdentificada,
    DateOnly? DataVencimento,
    DateOnly? PeriodoInicio,
    DateOnly? PeriodoFim,
    string? TipoMovimentacaoSugerido,
    string? Emissor,
    string? CartaoFinal,
    string? Portador,
    string? Parcela)
{
    public static ImportacaoWhatsappSuggestionPayload Parse(string payloadSugeridoJson)
    {
        if (string.IsNullOrWhiteSpace(payloadSugeridoJson))
        {
            return new ImportacaoWhatsappSuggestionPayload(null, null, null, null, null, null, null, null, null, null, null);
        }

        using var document = JsonDocument.Parse(payloadSugeridoJson);
        var root = document.RootElement;

        return new ImportacaoWhatsappSuggestionPayload(
            GetString(root, "descricao"),
            GetDecimal(root, "valor"),
            GetDate(root, "dataIdentificada"),
            GetDate(root, "dataVencimento"),
            GetDate(root, "periodoInicio"),
            GetDate(root, "periodoFim"),
            GetString(root, "tipoMovimentacaoSugerido"),
            GetString(root, "emissor"),
            GetString(root, "cartaoFinal"),
            GetString(root, "portador"),
            GetString(root, "parcela"));
    }

    public string? BuildLearningKey()
    {
        return NormalizeKey([Descricao]);
    }

    /// <summary>
    /// Parcelamento da compra. O campo <c>parcela</c> do extrator é a fonte preferida. Na falta dele, a
    /// descrição só indica parcelamento com marcador explícito ("PARC 03/12", "PARCELA 2 DE 5") ou com
    /// o "x/y" no fim da descrição que não seja a própria data da compra (INT-36): "PAG*LOJA 03/12"
    /// de uma compra feita em 03/12 é data, não "parcela 3 de 12", e "x/y" no meio do texto é ignorado.
    /// </summary>
    public ParcelamentoCompraCartaoInfo? GetParcelamentoCompraCartaoInfo()
    {
        Match match;
        if (!string.IsNullOrWhiteSpace(Parcela))
        {
            match = ParcelaRegex().Match(Parcela);
        }
        else if (!string.IsNullOrWhiteSpace(Descricao))
        {
            match = ParcelaComMarcadorRegex().Match(Descricao);
            if (!match.Success)
            {
                match = ParcelaNoFimRegex().Match(Descricao);
                if (match.Success && EhDataDaCompra(match))
                {
                    return null;
                }
            }
        }
        else
        {
            return null;
        }

        if (!match.Success)
        {
            return null;
        }

        var numeroParcela = int.Parse(match.Groups["atual"].Value, CultureInfo.InvariantCulture);
        var quantidadeParcelas = int.Parse(match.Groups["total"].Value, CultureInfo.InvariantCulture);

        if (numeroParcela < 1 || quantidadeParcelas < 2 || numeroParcela > quantidadeParcelas)
        {
            return null;
        }

        return new ParcelamentoCompraCartaoInfo(numeroParcela, quantidadeParcelas);
    }

    public string? BuildInstallmentSeriesKey()
    {
        var parcelamento = GetParcelamentoCompraCartaoInfo();
        if (parcelamento is null || !Valor.HasValue)
        {
            return null;
        }

        var descricaoBase = StripInstallmentMarker(Descricao);
        return NormalizeKey(
        [
            Emissor,
            CartaoFinal,
            Portador,
            descricaoBase,
            Valor.Value.ToString("0.00", CultureInfo.InvariantCulture),
            parcelamento.QuantidadeParcelas.ToString(CultureInfo.InvariantCulture)
        ]);
    }

    public string? BuildRecurringSeriesKey()
    {
        if (!Valor.HasValue)
        {
            return null;
        }

        var descricaoBase = StripInstallmentMarker(Descricao);
        return NormalizeKey(
        [
            "RECORRENTE",
            Emissor,
            CartaoFinal,
            Portador,
            descricaoBase,
            Valor.Value.ToString("0.00", CultureInfo.InvariantCulture)
        ]);
    }

    public DateOnly? GetProjectedExpenseDate(int monthOffset)
    {
        return DataIdentificada?.AddMonths(monthOffset);
    }

    public DateOnly? GetProjectedInvoiceDueDate(int monthOffset)
    {
        var baseDate = DataVencimento ?? DataIdentificada;
        return baseDate?.AddMonths(monthOffset);
    }

    public static string AtualizarMarcadorParcela(
        string descricao,
        int numeroParcela,
        int quantidadeParcelas)
    {
        if (string.IsNullOrWhiteSpace(descricao))
        {
            return descricao;
        }

        return ParcelaRegex().Replace(descricao, $"{numeroParcela}/{quantidadeParcelas}", 1);
    }

    private static string? GetString(JsonElement root, string propertyName)
    {
        return root.TryGetProperty(propertyName, out var property) && property.ValueKind == JsonValueKind.String
            ? property.GetString()
            : null;
    }

    private static decimal? GetDecimal(JsonElement root, string propertyName)
    {
        if (!root.TryGetProperty(propertyName, out var property))
        {
            return null;
        }

        return property.ValueKind switch
        {
            JsonValueKind.Number when property.TryGetDecimal(out var decimalValue) => decimalValue,
            // Valor em texto: o formato é decidido pelo separador, não pela cultura do processo (LOG-10).
            JsonValueKind.String when ValorMonetarioParser.TryParse(property.GetString(), out var stringValue) => stringValue,
            _ => null
        };
    }

    private static readonly string[] FormatosData = ["yyyy-MM-dd", "dd/MM/yyyy", "d/M/yyyy"];

    private static DateOnly? GetDate(JsonElement root, string propertyName)
    {
        if (!root.TryGetProperty(propertyName, out var property) || property.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        // ISO primeiro e dd/MM/aaaa como alternativa explícita; nunca a cultura do processo (LOG-10).
        var texto = property.GetString()?.Trim();
        return DateOnly.TryParseExact(texto, FormatosData, CultureInfo.InvariantCulture, DateTimeStyles.None, out var value)
            ? value
            : null;
    }

    private static string? NormalizeKey(IEnumerable<string?> parts)
    {
        var normalized = new string(
            string.Concat(parts.Where(part => !string.IsNullOrWhiteSpace(part)).Select(part => part!.Trim().ToUpperInvariant()))
                .Where(char.IsLetterOrDigit)
                .ToArray());

        if (string.IsNullOrWhiteSpace(normalized))
        {
            return null;
        }

        return normalized.Length <= 180 ? normalized : normalized[..180];
    }

    private bool EhDataDaCompra(Match match) =>
        DataIdentificada.HasValue &&
        int.Parse(match.Groups["atual"].Value, CultureInfo.InvariantCulture) == DataIdentificada.Value.Day &&
        int.Parse(match.Groups["total"].Value, CultureInfo.InvariantCulture) == DataIdentificada.Value.Month;

    private static string? StripInstallmentMarker(string? descricao)
    {
        if (string.IsNullOrWhiteSpace(descricao))
        {
            return null;
        }

        var semParcela = ParcelaRegex().Replace(descricao, string.Empty);
        var compactada = string.Join(' ', semParcela.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        return string.IsNullOrWhiteSpace(compactada) ? descricao.Trim() : compactada;
    }

    [GeneratedRegex(@"(?<!\d)(?<atual>\d{1,2})\s*/\s*(?<total>\d{1,2})(?!\d)")]
    private static partial Regex ParcelaRegex();

    [GeneratedRegex(@"\bPARC(?:ELA|ELADO)?\.?\s*(?<atual>\d{1,2})\s*(?:/|DE)\s*(?<total>\d{1,2})(?!\d)", RegexOptions.IgnoreCase)]
    private static partial Regex ParcelaComMarcadorRegex();

    [GeneratedRegex(@"(?<![\d/])(?<atual>\d{1,2})\s*/\s*(?<total>\d{1,2})\s*$")]
    private static partial Regex ParcelaNoFimRegex();
}

public sealed record ParcelamentoCompraCartaoInfo(int NumeroParcela, int QuantidadeParcelas);
