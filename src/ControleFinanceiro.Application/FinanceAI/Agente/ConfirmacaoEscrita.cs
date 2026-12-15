using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ControleFinanceiro.Application.FinanceAI.Agente.Referencias;
using ControleFinanceiro.Application.FinanceAI.Tools;

namespace ControleFinanceiro.Application.FinanceAI.Agente;

/// <summary>
/// Ferramenta que já implementa o protocolo de confirmação em duas etapas
/// (ex.: <see cref="Operacoes.OperacaoTool"/>) e dispensa o protocolo genérico.
/// </summary>
public interface IFerramentaComConfirmacaoPropria;

/// <summary>
/// Ferramenta de escrita genérica cujos efeitos são todos no banco: antes de emitir o
/// código de confirmação, o executor simula a execução inteira com rollback
/// (<see cref="Common.Persistence.ISimulacaoEscrita"/>), de modo que operação inválida
/// (validação/bloqueio do AppService da tela) é recusada na primeira chamada — o usuário
/// nunca confirma um resumo que ainda vai falhar. Ferramenta com efeito externo
/// (LLM/fila, arquivo, envio) NÃO implementa: o rollback não desfaz o efeito, e a
/// validação completa dela continua na execução confirmada.
/// </summary>
public interface IFerramentaComSimulacaoPrevia;

/// <summary>
/// Protocolo de confirmação garantido por código para toda ferramenta que grava
/// (tudo o que não está em <see cref="FerramentasSomenteLeitura"/>): a primeira
/// chamada nunca grava, devolve "aguardando_confirmacao" com o resumo dos
/// argumentos e um código; só a chamada repetida com os MESMOS argumentos e o
/// código executa. É o mesmo protocolo das operações guiadas, aplicado no
/// despacho (chat, WhatsApp e MCP) — texto de anexo ou de mensagem importada
/// não consegue, sozinho, disparar uma escrita sem um resumo exibido ao usuário.
/// O código é aleatório e guardado no servidor (<see cref="IRegistroConfirmacoes"/>):
/// expira, é de uso único e não vale no mesmo turno em que foi emitido (SEG-12).
/// </summary>
public static class ConfirmacaoEscrita
{
    public const string CampoConfirmacao = "confirmacao";

    private const string Protocolo =
        " ESCRITA COM CONFIRMAÇÃO: a primeira chamada não grava nada e devolve \"aguardando_confirmacao\" com um resumo " +
        "e o código em \"confirmacao\". Mostre o resumo ao usuário, peça um \"sim\" explícito e só então chame de novo " +
        "com os MESMOS argumentos e o código. Argumentos inválidos são recusados já na primeira chamada, sem código.";

    private const int MaximoValorResumo = 200;

    public static bool Exige(IFinanceTool ferramenta) =>
        ferramenta is not IFerramentaComConfirmacaoPropria && !FerramentasSomenteLeitura.Contem(ferramenta.Name);

    /// <summary>Descrição enviada ao modelo/cliente MCP (com o protocolo, se a ferramenta grava).</summary>
    public static string Descricao(IFinanceTool ferramenta) =>
        (Exige(ferramenta) ? ferramenta.Description + Protocolo : ferramenta.Description)
        + (FerramentasComLote.Contem(ferramenta.Name) ? FerramentasComLote.Descricao : string.Empty);

    /// <summary>
    /// Schema enviado ao modelo/cliente MCP: com o campo "confirmacao" (se a ferramenta
    /// grava) e "additionalProperties": false em todo objeto com campos declarados —
    /// campo fora do schema é recusado pelo servidor, não ignorado em silêncio.
    /// </summary>
    public static string Schema(IFinanceTool ferramenta)
    {
        JsonObject esquema;
        try
        {
            esquema = JsonNode.Parse(ferramenta.InputSchema) as JsonObject ?? new JsonObject();
        }
        catch (JsonException)
        {
            if (!Exige(ferramenta))
                return ferramenta.InputSchema;
            esquema = new JsonObject();
        }

        esquema["type"] ??= "object";
        if (esquema["properties"] is not JsonObject propriedades)
        {
            propriedades = new JsonObject();
            esquema["properties"] = propriedades;
        }

        if (FerramentasComLote.Contem(ferramenta.Name))
        {
            var propriedadesItem = (JsonObject)propriedades.DeepClone();
            propriedadesItem.Remove(CampoConfirmacao);
            FerramentasComLote.AplicarNoSchema(esquema, propriedadesItem, esquema["required"] as JsonArray);
        }

        if (Exige(ferramenta))
        {
            propriedades[CampoConfirmacao] = new JsonObject
            {
                ["type"] = "string",
                ["description"] = "Código devolvido em \"aguardando_confirmacao\". Envie SOMENTE depois que o usuário confirmar explicitamente o resumo."
            };
        }

        FecharObjetos(esquema);
        return esquema.ToJsonString(AgenteJson.Opcoes);
    }

    private static void FecharObjetos(JsonNode? no)
    {
        switch (no)
        {
            case JsonObject objeto:
                if (objeto["properties"] is JsonObject)
                    objeto["additionalProperties"] = false;
                foreach (var (_, valor) in objeto)
                    FecharObjetos(valor);
                break;
            case JsonArray lista:
                foreach (var item in lista)
                    FecharObjetos(item);
                break;
        }
    }

    /// <summary>Retira o código de confirmação dos argumentos (a ferramenta nunca o recebe).</summary>
    public static string? ExtrairCodigo(JsonObject entrada)
    {
        var codigo = entrada[CampoConfirmacao]?.ToString()?.Trim();
        entrada.Remove(CampoConfirmacao);
        return string.IsNullOrEmpty(codigo) ? null : codigo;
    }

    /// <summary>Impressão da intenção: a mesma ferramenta, família, usuário e argumentos (em qualquer ordem).</summary>
    public static string CalcularImpressao(string nomeFerramenta, ToolContext contexto, JsonObject argumentos)
    {
        var material = $"{nomeFerramenta}|{contexto.FamiliaId}|{contexto.UsuarioId}|{Canonizar(argumentos)}";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(material))).ToLowerInvariant();
    }

    /// <summary>Resposta da primeira etapa: nada foi gravado.</summary>
    public static string AguardandoConfirmacao(
        IFinanceTool ferramenta,
        JsonObject argumentos,
        string codigo,
        string? aviso,
        IReadOnlyList<ReferenciaResolvidaInfo> resolvidas,
        string? previa = null)
    {
        var avisos = new List<string>();
        if (aviso is not null)
            avisos.Add(aviso);

        return AgenteJson.Serializar(new
        {
            status = "aguardando_confirmacao",
            operacao = ferramenta.Name,
            resumo = Resumo(argumentos, resolvidas),
            previa,
            avisos = avisos.Count > 0 ? avisos : null,
            confirmacao = codigo,
            proximoPasso = "Nada foi gravado. Mostre o resumo ao usuário (em linguagem simples, com os nomes) e pergunte se pode confirmar. " +
                $"Somente após um \"sim\" explícito, chame {ferramenta.Name} de novo com os mesmos argumentos e \"confirmacao\": \"{codigo}\". " +
                "Se o usuário alterar algo, chame sem o código para gerar um novo resumo."
        });
    }

    /// <summary>Campo de dados que a ferramenta devolve para aparecer no resumo da confirmação.</summary>
    public const string CampoPrevia = "previaConfirmacao";

    /// <summary>Texto de prévia (ex.: o que a mesclagem vai mover) da saída simulada, se houver.</summary>
    public static string? ExtrairPrevia(string saida) =>
        AgenteJson.TentarObjeto(saida)?["dados"] is JsonObject dados && dados[CampoPrevia] is JsonValue v &&
        v.TryGetValue<string>(out var texto) && !string.IsNullOrWhiteSpace(texto)
            ? texto
            : null;

    internal static string Resumo(JsonObject argumentos, IReadOnlyList<ReferenciaResolvidaInfo> resolvidas)
    {
        var sb = new StringBuilder();
        foreach (var (campo, valor) in argumentos.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            // Null explícito é "limpar o campo" (paridade com apagar na tela): o resumo
            // precisa mostrar, senão o usuário confirma sem ver o que será apagado.
            var exibicao = valor is null
                ? "(limpar)"
                : resolvidas.FirstOrDefault(r => r.Campo == campo)?.Nome ?? Exibir(valor);
            sb.Append("• ").Append(campo).Append(": ").Append(exibicao).AppendLine();
        }

        return sb.Length == 0 ? "(sem argumentos)" : sb.ToString().TrimEnd();
    }

    private static string Exibir(JsonNode valor)
    {
        var texto = valor is JsonValue v && v.GetValueKind() == JsonValueKind.String
            ? v.GetValue<string>()
            : valor.ToJsonString(AgenteJson.Opcoes);
        if (string.IsNullOrWhiteSpace(texto))
            return "(limpar)";
        return texto.Length > MaximoValorResumo ? texto[..MaximoValorResumo] + "…" : texto;
    }

    /// <summary>JSON com as chaves em ordem: a mesma intenção gera o mesmo código.</summary>
    internal static string Canonizar(JsonNode? no) => no switch
    {
        null => "null",
        // Null explícito (limpar campo) entra na impressão: omitir o campo e limpar
        // são intenções diferentes e não podem compartilhar o mesmo código.
        JsonObject obj => "{" + string.Join(",", obj
            .OrderBy(p => p.Key, StringComparer.Ordinal)
            .Select(p => JsonSerializer.Serialize(p.Key) + ":" + Canonizar(p.Value))) + "}",
        JsonArray arr => "[" + string.Join(",", arr.Select(Canonizar)) + "]",
        _ => no.ToJsonString()
    };
}
