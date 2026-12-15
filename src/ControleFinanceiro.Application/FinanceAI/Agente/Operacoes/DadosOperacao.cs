using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using ControleFinanceiro.SharedKernel.Abstractions;

namespace ControleFinanceiro.Application.FinanceAI.Agente.Operacoes;

/// <summary>
/// Leitura tolerante dos argumentos enviados pela LLM: aceita "45,90",
/// "R$ 1.234,56", "15/12/2026", "hoje", "ontem", "sim"/"não". Formatos
/// inválidos viram pendências (a LLM pergunta de novo) em vez de exceções.
/// </summary>
public sealed partial class DadosOperacao(JsonObject json, DateOnly hoje)
{
    private readonly List<PendenciaCampo> _errosFormato = [];

    public DateOnly Hoje { get; } = hoje;

    public IReadOnlyList<PendenciaCampo> ErrosFormato => _errosFormato;

    public bool Informado(string campo) => json[campo] switch
    {
        JsonArray lista => lista.Count > 0,
        _ => Bruto(campo) is { } v && v.Trim().Length > 0
    };

    /// <summary>
    /// Itens de um campo lista (rateios, meios de pagamento), cada um lido com as
    /// mesmas regras tolerantes dos campos escalares. Campo ausente ou lista vazia
    /// devolve lista vazia; valor que não é lista de objetos vira pendência de formato.
    /// </summary>
    public IReadOnlyList<DadosOperacao> Itens(string campo)
    {
        switch (json[campo])
        {
            case null:
                return [];
            case JsonValue v when v.GetValueKind() == JsonValueKind.Null:
                return [];
            case JsonArray lista:
                var itens = new List<DadosOperacao>();
                foreach (var item in lista)
                {
                    if (item is JsonObject objeto)
                        itens.Add(new DadosOperacao(objeto, Hoje));
                    else
                        Invalido(campo, $"Cada item de '{campo}' deve ser um objeto com os campos do item.");
                }
                return itens;
            default:
                Invalido(campo, $"'{campo}' deve ser uma lista de objetos.");
                return [];
        }
    }

    /// <summary>
    /// O campo veio na chamada, mesmo com valor null ou vazio. É o que distingue
    /// "não informado" (manter o cadastro atual) de "limpar" (null/"" volta o
    /// campo anulável para vazio, como apagar o campo na tela).
    /// </summary>
    public bool Presente(string campo) => json.ContainsKey(campo);

    public string? Texto(string campo)
    {
        var valor = Bruto(campo)?.Trim();
        return string.IsNullOrEmpty(valor) ? null : valor;
    }

    /// <summary>LOG-29: teto dos valores aceitos (cabe em numeric(18,2) com folga e barra "1e30").</summary>
    public const decimal ValorMaximo = 999_999_999.99m;

    public decimal? Decimal(string campo)
    {
        if (json[campo] is JsonValue jv && jv.GetValueKind() == JsonValueKind.Number)
        {
            if (jv.TryGetValue<decimal>(out var numero) && Math.Abs(numero) <= ValorMaximo)
                return numero;

            Invalido(campo, MensagemForaDaFaixa);
            return null;
        }

        var texto = Texto(campo);
        if (texto is null)
            return null;

        if (TentarDecimal(texto, out var valor))
        {
            if (Math.Abs(valor) <= ValorMaximo)
                return valor;

            Invalido(campo, MensagemForaDaFaixa);
            return null;
        }

        Invalido(campo, $"'{texto}' não é um valor numérico válido. Use, por exemplo, 45.90.");
        return null;
    }

    private const string MensagemForaDaFaixa = "Valor fora da faixa permitida (máximo de 999.999.999,99).";

    public int? Inteiro(string campo)
    {
        if (json[campo] is JsonValue jv && jv.GetValueKind() == JsonValueKind.Number && jv.TryGetValue<decimal>(out var numero)
            && numero == Math.Truncate(numero) && numero is >= int.MinValue and <= int.MaxValue)
            return (int)numero;

        var texto = Texto(campo);
        if (texto is null)
            return null;

        var digitos = SomenteNumeroInteiro().Match(texto);
        if (digitos.Success && int.TryParse(digitos.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var valor))
            return valor;

        Invalido(campo, $"'{texto}' não é um número inteiro válido.");
        return null;
    }

    public bool? Booleano(string campo)
    {
        if (json[campo] is JsonValue jv)
        {
            if (jv.GetValueKind() is JsonValueKind.True) return true;
            if (jv.GetValueKind() is JsonValueKind.False) return false;
        }

        var texto = Texto(campo);
        if (texto is null)
            return null;

        switch (CorrespondenciaTextoNormalizar(texto))
        {
            case "true" or "sim" or "s" or "yes" or "1" or "pago" or "recebido" or "ja paguei" or "ja pago":
                return true;
            case "false" or "nao" or "n" or "no" or "0":
                return false;
            default:
                Invalido(campo, $"'{texto}' não é sim/não.");
                return null;
        }
    }

    public DateOnly? Data(string campo)
    {
        var texto = Texto(campo);
        if (texto is null)
            return null;

        switch (CorrespondenciaTextoNormalizar(texto))
        {
            case "hoje": return Hoje;
            case "ontem": return Hoje.AddDays(-1);
            case "anteontem": return Hoje.AddDays(-2);
            case "amanha": return Hoje.AddDays(1);
        }

        string[] formatos = ["yyyy-MM-dd", "dd/MM/yyyy", "d/M/yyyy", "dd/MM/yy", "d/M/yy", "dd-MM-yyyy", "yyyy-MM-ddTHH:mm:ss", "yyyy-MM-ddTHH:mm:ssZ"];
        if (DateOnly.TryParseExact(texto, formatos, CultureInfo.InvariantCulture, DateTimeStyles.None, out var data))
            return data;

        // "15/12" → ano corrente
        var diaMes = DiaMes().Match(texto);
        if (diaMes.Success
            && int.TryParse(diaMes.Groups[1].Value, CultureInfo.InvariantCulture, out var dia)
            && int.TryParse(diaMes.Groups[2].Value, CultureInfo.InvariantCulture, out var mes)
            && mes is >= 1 and <= 12 && dia >= 1 && dia <= DateTime.DaysInMonth(Hoje.Year, mes))
            return new DateOnly(Hoje.Year, mes, dia);

        // Data/hora ISO ("2026-12-11T10:00:00-03:00"). Só formatos que começam pelo ano,
        // para "03/04" nunca ser lido no padrão americano (mês/dia).
        if (AnoPrimeiro().IsMatch(texto)
            && DateTimeOffset.TryParse(texto, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var dataHora))
            return DateOnly.FromDateTime(dataHora.DateTime);

        Invalido(campo, $"'{texto}' não é uma data válida. Use AAAA-MM-DD ou dd/MM/aaaa.");
        return null;
    }

    /// <summary>
    /// Lista de objetos (rateios, divisão): null se o campo não veio; lista vazia
    /// com erro de formato registrado se veio em formato inválido.
    /// </summary>
    public IReadOnlyList<DadosOperacao>? Lista(string campo)
    {
        var no = json[campo];
        if (no is null || no.GetValueKind() == JsonValueKind.Null)
            return null;

        if (no is not JsonArray lista)
        {
            Invalido(campo, $"'{campo}' deve ser uma lista de objetos.");
            return [];
        }

        var itens = new List<DadosOperacao>(lista.Count);
        foreach (var item in lista)
        {
            if (item is JsonObject objeto)
                itens.Add(new DadosOperacao(objeto, Hoje));
            else
            {
                Invalido(campo, $"'{campo}' deve ser uma lista de objetos.");
                return [];
            }
        }

        return itens;
    }

    private string? Bruto(string campo) => json[campo] switch
    {
        null => null,
        JsonValue v when v.GetValueKind() == JsonValueKind.String => v.GetValue<string>(),
        JsonValue v when v.GetValueKind() == JsonValueKind.Null => null,
        JsonNode n => n.ToJsonString().Trim('"')
    };

    private void Invalido(string campo, string mensagem) =>
        _errosFormato.Add(new PendenciaCampo(campo, mensagem));

    private static string CorrespondenciaTextoNormalizar(string texto) =>
        Referencias.CorrespondenciaTexto.Normalizar(texto);

    public static bool TentarDecimal(string texto, out decimal valor)
    {
        var limpo = texto.Replace("R$", string.Empty, StringComparison.OrdinalIgnoreCase)
            .Replace(" ", string.Empty, StringComparison.Ordinal)
            .Replace("\u00A0", string.Empty, StringComparison.Ordinal);

        if (limpo.Contains(',', StringComparison.Ordinal))
            limpo = limpo.Replace(".", string.Empty, StringComparison.Ordinal).Replace(',', '.');
        else if (MilharComPonto().IsMatch(limpo))
            limpo = limpo.Replace(".", string.Empty, StringComparison.Ordinal);

        return decimal.TryParse(limpo, NumberStyles.Number, CultureInfo.InvariantCulture, out valor);
    }

    [GeneratedRegex(@"^-?\d{1,3}(\.\d{3})+$")]
    private static partial Regex MilharComPonto();

    [GeneratedRegex(@"^-?\d+")]
    private static partial Regex SomenteNumeroInteiro();

    [GeneratedRegex(@"^\d{4}-\d{2}-\d{2}")]
    private static partial Regex AnoPrimeiro();

    [GeneratedRegex(@"^(\d{1,2})[/\-](\d{1,2})$")]
    private static partial Regex DiaMes();
}
