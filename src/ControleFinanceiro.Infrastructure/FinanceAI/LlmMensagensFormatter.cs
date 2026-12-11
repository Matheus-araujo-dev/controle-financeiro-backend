using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ControleFinanceiro.Application.FinanceAI;
using ControleFinanceiro.Application.FinanceAI.Agente;

namespace ControleFinanceiro.Infrastructure.FinanceAI;

/// <summary>
/// Converte o histórico neutro (<see cref="LlmMessage"/>) para o formato de
/// cada provedor, preservando chamadas de ferramenta e resultados nativos.
/// </summary>
public static class LlmMensagensFormatter
{
    /// <summary>Formato da Messages API da Anthropic (tool_use / tool_result, imagens em blocos).</summary>
    public static JsonArray ParaAnthropic(IReadOnlyList<LlmMessage> mensagens)
    {
        var resultado = new JsonArray();
        foreach (var mensagem in mensagens)
        {
            var (papel, blocos) = mensagem.Role switch
            {
                LlmRole.Assistant => ("assistant", BlocosAssistenteAnthropic(mensagem)),
                LlmRole.ToolResult => ("user", new List<JsonObject>
                {
                    new()
                    {
                        ["type"] = "tool_result",
                        ["tool_use_id"] = mensagem.ToolUseId ?? string.Empty,
                        ["content"] = TextoNaoVazio(mensagem.Content),
                        ["is_error"] = mensagem.IsError
                    }
                }),
                _ => ("user", BlocosUsuarioAnthropic(mensagem))
            };

            if (blocos.Count == 0)
                continue;

            // A API exige alternância user/assistant: mensagens consecutivas do mesmo papel
            // (ex.: vários tool_result seguidos) viram uma só, com os blocos em ordem.
            if (resultado.Count > 0 && resultado[^1]!["role"]!.GetValue<string>() == papel)
            {
                var conteudo = resultado[^1]!["content"]!.AsArray();
                foreach (var bloco in blocos)
                    conteudo.Add(bloco);
                continue;
            }

            resultado.Add(new JsonObject
            {
                ["role"] = papel,
                ["content"] = new JsonArray([.. blocos])
            });
        }

        return resultado;
    }

    /// <summary>Formato chat/completions (OpenAI e compatíveis): tool_calls no assistente e role "tool".</summary>
    public static JsonArray ParaOpenAi(string systemPrompt, IReadOnlyList<LlmMessage> mensagens)
    {
        var resultado = new JsonArray { new JsonObject { ["role"] = "system", ["content"] = systemPrompt } };
        foreach (var mensagem in mensagens)
        {
            switch (mensagem.Role)
            {
                case LlmRole.Assistant when mensagem.ToolCalls is { Count: > 0 }:
                    resultado.Add(new JsonObject
                    {
                        ["role"] = "assistant",
                        ["content"] = string.IsNullOrWhiteSpace(mensagem.Content) ? null : mensagem.Content,
                        ["tool_calls"] = new JsonArray([.. mensagem.ToolCalls.Select(c => (JsonNode)new JsonObject
                        {
                            ["id"] = c.ToolUseId,
                            ["type"] = "function",
                            ["function"] = new JsonObject
                            {
                                ["name"] = c.ToolName,
                                ["arguments"] = EntradaObjeto(c.InputJson).ToJsonString(AgenteJson.Opcoes)
                            }
                        })])
                    });
                    break;

                case LlmRole.Assistant:
                    resultado.Add(new JsonObject { ["role"] = "assistant", ["content"] = TextoNaoVazio(mensagem.Content) });
                    break;

                case LlmRole.ToolResult:
                    resultado.Add(new JsonObject
                    {
                        ["role"] = "tool",
                        ["tool_call_id"] = mensagem.ToolUseId ?? string.Empty,
                        ["content"] = TextoNaoVazio(mensagem.Content)
                    });
                    break;

                case LlmRole.User when mensagem.ImageBase64 is not null && mensagem.ImageMimeType is not null:
                    resultado.Add(new JsonObject
                    {
                        ["role"] = "user",
                        ["content"] = new JsonArray(
                            new JsonObject
                            {
                                ["type"] = "image_url",
                                ["image_url"] = new JsonObject { ["url"] = $"data:{mensagem.ImageMimeType};base64,{mensagem.ImageBase64}" }
                            },
                            new JsonObject { ["type"] = "text", ["text"] = TextoNaoVazio(mensagem.Content) })
                    });
                    break;

                default:
                    resultado.Add(new JsonObject { ["role"] = "user", ["content"] = TextoNaoVazio(mensagem.Content) });
                    break;
            }
        }

        return resultado;
    }

    /// <summary>
    /// Representação em texto para provedores sem tool calling nativo no
    /// histórico (ex.: watcher externo do Muse): o modelo ainda vê o que foi
    /// chamado e o resultado.
    /// </summary>
    public static string ParaTexto(LlmMessage mensagem)
    {
        switch (mensagem.Role)
        {
            case LlmRole.Assistant when mensagem.ToolCalls is { Count: > 0 }:
                var sb = new StringBuilder();
                if (!string.IsNullOrWhiteSpace(mensagem.Content))
                    sb.AppendLine(mensagem.Content.Trim());
                foreach (var chamada in mensagem.ToolCalls)
                    sb.Append("[chamada de ferramenta ").Append(chamada.ToolName).Append(" id=").Append(chamada.ToolUseId)
                        .Append("] ").AppendLine(EntradaObjeto(chamada.InputJson).ToJsonString(AgenteJson.Opcoes));
                return sb.ToString().TrimEnd();

            case LlmRole.ToolResult:
                return $"[resultado da ferramenta id={mensagem.ToolUseId}{(mensagem.IsError ? " (erro)" : string.Empty)}] {mensagem.Content}";

            default:
                return mensagem.Content;
        }
    }

    /// <summary>Concatena todos os blocos de texto de uma resposta da Anthropic.</summary>
    public static string? TextoAnthropic(JsonArray blocos)
    {
        var textos = blocos
            .Where(b => b?["type"]?.GetValue<string>() == "text")
            .Select(b => b?["text"]?.GetValue<string>())
            .Where(t => !string.IsNullOrEmpty(t))
            .ToList();
        return textos.Count == 0 ? null : string.Join("\n", textos);
    }

    internal static JsonObject EntradaObjeto(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return [];

        try
        {
            return JsonNode.Parse(json) as JsonObject ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static List<JsonObject> BlocosAssistenteAnthropic(LlmMessage mensagem)
    {
        var blocos = new List<JsonObject>();
        if (!string.IsNullOrWhiteSpace(mensagem.Content))
            blocos.Add(new JsonObject { ["type"] = "text", ["text"] = mensagem.Content });

        foreach (var chamada in mensagem.ToolCalls ?? [])
        {
            blocos.Add(new JsonObject
            {
                ["type"] = "tool_use",
                ["id"] = chamada.ToolUseId,
                ["name"] = chamada.ToolName,
                ["input"] = EntradaObjeto(chamada.InputJson)
            });
        }

        return blocos;
    }

    private static List<JsonObject> BlocosUsuarioAnthropic(LlmMessage mensagem)
    {
        var blocos = new List<JsonObject>();
        if (mensagem.ImageBase64 is not null && mensagem.ImageMimeType is not null)
        {
            blocos.Add(new JsonObject
            {
                ["type"] = "image",
                ["source"] = new JsonObject
                {
                    ["type"] = "base64",
                    ["media_type"] = mensagem.ImageMimeType,
                    ["data"] = mensagem.ImageBase64
                }
            });
        }

        blocos.Add(new JsonObject { ["type"] = "text", ["text"] = TextoNaoVazio(mensagem.Content) });
        return blocos;
    }

    // As APIs rejeitam blocos de texto vazios.
    private static string TextoNaoVazio(string? texto) => string.IsNullOrWhiteSpace(texto) ? "(vazio)" : texto;
}
