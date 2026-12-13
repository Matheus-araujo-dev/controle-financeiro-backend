using ControleFinanceiro.Domain.FinanceAI;

namespace ControleFinanceiro.Application.FinanceAI.Agente;

/// <summary>
/// Reconstrói o histórico enviado à LLM. Além dos textos, devolve as chamadas
/// de ferramenta dos últimos turnos (com resultado), para que o modelo lembre
/// do que já consultou, dos IDs encontrados e do código de confirmação que
/// mostrou ao usuário — sem isso, um "sim" na mensagem seguinte perde o contexto.
/// </summary>
public static class HistoricoConversa
{
    /// <summary>Mensagens (user/assistant) anteriores mantidas no contexto.</summary>
    public const int MaximoMensagens = 24;

    /// <summary>Turnos mais recentes cujas chamadas de ferramenta são reenviadas.</summary>
    public const int TurnosComFerramentas = 3;

    /// <summary>Tamanho máximo do resultado de ferramenta reenviado do histórico.</summary>
    public const int MaximoCaracteresResultado = 3000;

    public const string StatusOk = "ok";
    public const string StatusErro = "erro";

    /// <summary>
    /// Data de corte para carregar chamadas de ferramenta: início dos últimos
    /// <see cref="TurnosComFerramentas"/> turnos (null = nenhuma mensagem anterior).
    /// </summary>
    public static DateTime? InicioTurnosComFerramentas(IEnumerable<AiMensagem> mensagens) =>
        mensagens.Where(m => m.Papel == "user")
            .Select(m => m.CreatedAtUtc)
            .Distinct()
            .OrderByDescending(d => d)
            .Take(TurnosComFerramentas)
            .Cast<DateTime?>()
            .LastOrDefault();

    public static List<LlmMessage> Montar(IEnumerable<AiMensagem> mensagens, IEnumerable<AiToolCall> chamadas)
    {
        var ordenadas = mensagens
            .Where(m => m.Papel is "user" or "assistant" && !string.IsNullOrWhiteSpace(m.Conteudo))
            .OrderBy(m => m.CreatedAtUtc)
            .ThenBy(m => m.Papel == "user" ? 0 : 1)
            .ToList();

        if (ordenadas.Count > MaximoMensagens)
            ordenadas = ordenadas.Skip(ordenadas.Count - MaximoMensagens).ToList();

        // O histórico precisa começar por uma mensagem do usuário.
        var inicio = ordenadas.FindIndex(m => m.Papel == "user");
        if (inicio < 0)
            return [];
        ordenadas = ordenadas.Skip(inicio).ToList();

        var corte = InicioTurnosComFerramentas(ordenadas);
        var recentes = chamadas.Where(c => corte.HasValue && c.CreatedAtUtc >= corte.Value).ToList();
        // LOG-28: o turno de uma chamada é a resposta do assistente que ela referencia (MensagemId).
        // Registros antigos, sem MensagemId, continuam associados pelo mesmo CreatedAtUtc.
        var porMensagem = recentes
            .Where(c => c.MensagemId.HasValue)
            .GroupBy(c => c.MensagemId!.Value)
            .ToDictionary(g => g.Key, g => g.OrderBy(c => c.Id).ToList());
        var porHorario = recentes
            .Where(c => !c.MensagemId.HasValue)
            .GroupBy(c => c.CreatedAtUtc)
            .ToDictionary(g => g.Key, g => g.OrderBy(c => c.Id).ToList());

        var resultado = new List<LlmMessage>(ordenadas.Count);
        foreach (var mensagem in ordenadas)
        {
            if (mensagem.Papel == "user")
            {
                // Duas mensagens seguidas do usuário (ex.: resposta perdida) viram uma só.
                if (resultado.Count > 0 && resultado[^1].Role == LlmRole.User)
                    resultado[^1] = resultado[^1] with { Content = resultado[^1].Content + "\n\n" + mensagem.Conteudo };
                else
                    resultado.Add(new LlmMessage(LlmRole.User, mensagem.Conteudo));
                continue;
            }

            if (resultado.Count == 0)
                continue;

            var doTurno = porMensagem.GetValueOrDefault(mensagem.Id) ?? porHorario.GetValueOrDefault(mensagem.CreatedAtUtc);
            if (doTurno is not null && resultado[^1].Role == LlmRole.User)
            {
                foreach (var chamada in doTurno)
                {
                    var id = "h" + chamada.Id.ToString("N");
                    resultado.Add(new LlmMessage(LlmRole.Assistant, string.Empty)
                    {
                        ToolCalls = [new LlmToolCall(chamada.NomeFerramenta, NormalizarEntrada(chamada.InputJson), id)]
                    });
                    resultado.Add(new LlmMessage(LlmRole.ToolResult, Truncar(chamada.OutputJson))
                    {
                        ToolUseId = id,
                        IsError = chamada.Status == StatusErro
                    });
                }
            }

            if (resultado[^1].Role == LlmRole.Assistant && resultado[^1].ToolCalls is null)
                resultado[^1] = resultado[^1] with { Content = resultado[^1].Content + "\n\n" + mensagem.Conteudo };
            else
                resultado.Add(new LlmMessage(LlmRole.Assistant, mensagem.Conteudo));
        }

        return resultado;
    }

    public static string Truncar(string texto, int maximo = MaximoCaracteresResultado) =>
        texto.Length <= maximo
            ? texto
            : string.Concat(texto.AsSpan(0, maximo), $"… [resultado truncado: {texto.Length - maximo} caracteres omitidos; consulte de novo se precisar]");

    private static string NormalizarEntrada(string entrada) =>
        AgenteJson.TentarObjeto(entrada) is { } objeto ? objeto.ToJsonString(AgenteJson.Opcoes) : "{}";
}
