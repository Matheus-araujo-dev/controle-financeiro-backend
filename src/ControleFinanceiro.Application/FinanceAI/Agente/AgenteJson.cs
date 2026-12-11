using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Unicode;

namespace ControleFinanceiro.Application.FinanceAI.Agente;

/// <summary>
/// Serialização padronizada das respostas de ferramentas do agente: camelCase,
/// sem nulos e com acentos legíveis (menos tokens e menos ambiguidade para a LLM).
/// </summary>
public static class AgenteJson
{
    public static readonly JsonSerializerOptions Opcoes = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All),
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    public static string Serializar(object valor) => JsonSerializer.Serialize(valor, Opcoes);

    public static JsonObject? TentarObjeto(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;

        try
        {
            return JsonNode.Parse(json) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Uma saída de ferramenta indica falha quando traz "erro" ou "sucesso": false.
    /// Saídas que não são objeto JSON (texto livre) são consideradas sucesso.
    /// </summary>
    public static bool IndicaFalha(string? saida)
    {
        var obj = TentarObjeto(saida);
        if (obj is null)
            return false;

        if (obj.ContainsKey("erro"))
            return true;

        return obj["sucesso"] is JsonValue sucesso
            && sucesso.TryGetValue<bool>(out var ok)
            && !ok;
    }
}
