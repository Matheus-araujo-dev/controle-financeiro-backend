using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ControleFinanceiro.Application.FinanceAI.Tools;

namespace ControleFinanceiro.Application.FinanceAI.Agente;

/// <summary>
/// Validação do schema da ferramenta antes de qualquer execução (paridade MCP × telas):
/// campo fora do <c>inputSchema</c> — typo incluído — é recusado com erro claro em vez de
/// ignorado em silêncio (o que fazia um campo opcional com typo virar padrão sem aviso).
/// Vale também para objetos aninhados (ex.: <c>itens[0].valor</c>). Não impõe
/// <c>required</c> nem tipos escalares estritos: quem valida obrigatoriedade é a
/// ferramenta/AppService (as operações guiadas precisam do "incompleto") e o parser é
/// tolerante de propósito ("45,90", "sim", "hoje"). Só o formato contêiner é conferido
/// (objeto/lista onde o schema pede objeto/lista, e vice-versa).
/// </summary>
public static class ValidadorEsquemaFerramenta
{
    private static readonly ConcurrentDictionary<string, JsonObject?> Esquemas = new(StringComparer.Ordinal);

    /// <summary>Erro estruturado (JSON) quando há campo desconhecido/formato contêiner errado; null quando válido.</summary>
    public static string? Validar(IFinanceTool ferramenta, JsonObject entrada)
    {
        var esquema = Esquemas.GetOrAdd(
            ferramenta.Name + "\n" + ferramenta.InputSchema,
            _ => TentarEsquema(ferramenta.InputSchema));
        if (esquema is null)
            return null; // Schema sem "properties" (ferramenta de teste/legada): nada a conferir.

        var pendencias = new List<PendenciaCampo>();
        ConferirObjeto(esquema, entrada, caminho: null, pendencias);
        if (pendencias.Count == 0)
            return null;

        var primeira = pendencias[0];
        return ErroFerramenta.Criar(
            CodigoErroFerramenta.EntradaInvalida,
            primeira.Mensagem,
            campo: primeira.Campo,
            opcoes: primeira.Opcoes,
            pendencias: pendencias,
            proximoPasso: "Corrija o nome/formato do campo conforme o schema da ferramenta e chame de novo. " +
                "Não invente campos: campo fora do schema é recusado, não ignorado.");
    }

    private static JsonObject? TentarEsquema(string inputSchema)
    {
        try
        {
            var esquema = JsonNode.Parse(inputSchema) as JsonObject;
            return esquema?["properties"] is JsonObject ? esquema : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static void ConferirObjeto(JsonObject esquema, JsonObject entrada, string? caminho, List<PendenciaCampo> pendencias)
    {
        if (esquema["properties"] is not JsonObject propriedades)
            return; // Objeto livre no schema: sem lista de campos para conferir.

        foreach (var (campo, valor) in entrada)
        {
            var caminhoCampo = caminho is null ? campo : $"{caminho}.{campo}";
            if (propriedades[campo] is not JsonObject definicao)
            {
                if (campo == ConfirmacaoEscrita.CampoConfirmacao)
                    continue; // Protocolo de confirmação: vale mesmo fora do schema declarado.

                var sugestao = Sugerir(campo, propriedades);
                pendencias.Add(new PendenciaCampo(
                    caminhoCampo,
                    sugestao is null
                        ? $"Campo '{caminhoCampo}' não existe nesta ferramenta. Campos aceitos: {string.Join(", ", propriedades.Select(p => p.Key))}."
                        : $"Campo '{caminhoCampo}' não existe nesta ferramenta. Você quis dizer '{sugestao}'?",
                    sugestao is null ? null : [new OpcaoSugerida(sugestao, $"Usar '{sugestao}'")]));
                continue;
            }

            ConferirValor(definicao, valor, caminhoCampo, pendencias);
        }
    }

    private static void ConferirValor(JsonObject definicao, JsonNode? valor, string caminho, List<PendenciaCampo> pendencias)
    {
        if (valor is null)
            return; // Null limpa campo anulável; obrigatoriedade é da ferramenta.

        var tipo = definicao["type"]?.GetValue<string>();
        switch (tipo)
        {
            case "object" when valor is not JsonObject:
                pendencias.Add(new PendenciaCampo(caminho, $"Campo '{caminho}' deve ser um objeto JSON."));
                break;
            case "object":
                ConferirObjeto(definicao, (JsonObject)valor, caminho, pendencias);
                break;
            case "array" when valor is not JsonArray:
                pendencias.Add(new PendenciaCampo(caminho, $"Campo '{caminho}' deve ser uma lista (array JSON)."));
                break;
            case "array" when definicao["items"] is JsonObject item:
                var lista = (JsonArray)valor;
                for (var i = 0; i < lista.Count; i++)
                    ConferirValor(item, lista[i], $"{caminho}[{i}]", pendencias);
                break;
            case "string" or "number" or "integer" or "boolean" when valor is JsonObject or JsonArray:
                pendencias.Add(new PendenciaCampo(caminho, $"Campo '{caminho}' deve ser um valor simples ({tipo}), não objeto/lista."));
                break;
        }
    }

    /// <summary>Campo aceito mais parecido (caixa/acento ignorados, distância de edição pequena).</summary>
    private static string? Sugerir(string campo, JsonObject propriedades)
    {
        var normalizado = Normalizar(campo);
        string? melhor = null;
        var melhorDistancia = int.MaxValue;
        foreach (var aceito in propriedades.Select(p => p.Key))
        {
            var distancia = Distancia(normalizado, Normalizar(aceito));
            if (distancia < melhorDistancia)
            {
                melhorDistancia = distancia;
                melhor = aceito;
            }
        }

        // Só sugere quando é plausível ser typo do mesmo campo, não um campo qualquer.
        var limite = Math.Max(2, normalizado.Length / 3);
        return melhorDistancia <= limite ? melhor : null;
    }

    private static string Normalizar(string texto)
    {
        var decomposto = texto.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposto.Length);
        foreach (var c in decomposto)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                sb.Append(char.ToLowerInvariant(c));
        }

        return sb.ToString();
    }

    private static int Distancia(string a, string b)
    {
        var anterior = Enumerable.Range(0, b.Length + 1).ToArray();
        for (var i = 1; i <= a.Length; i++)
        {
            var atual = new int[b.Length + 1];
            atual[0] = i;
            for (var j = 1; j <= b.Length; j++)
            {
                atual[j] = Math.Min(
                    Math.Min(atual[j - 1] + 1, anterior[j] + 1),
                    anterior[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
            }

            anterior = atual;
        }

        return anterior[b.Length];
    }
}
