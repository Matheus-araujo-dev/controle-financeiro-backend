using System.Text.Json;
using System.Text.Json.Nodes;
using ControleFinanceiro.Application.Common.Exceptions;
using ControleFinanceiro.Application.FinanceAI.Agente;
using ControleFinanceiro.Application.Notificacoes;
using ControleFinanceiro.Contracts.Alertas;
using ControleFinanceiro.Domain.FinanceAI;

namespace ControleFinanceiro.Application.FinanceAI.Tools;

/// <summary>
/// Alertas vigentes hoje. Padrão igual ao banner da tela inicial (GET /alertas/ativos): tipos com o canal
/// "tela" e sem os dispensados. Com todosOsCanais=true, todos os tipos ativos em qualquer canal.
/// </summary>
public sealed class BuscarAlertasTool(PreferenciasAlertaAppService preferencias) : IFinanceTool
{
    public string Name => "buscar_alertas";
    public string Description =>
        "Lista os alertas vigentes hoje, como o banner da tela inicial (tipos com o canal tela, sem os dispensados): contas a pagar/receber vencendo, " +
        "faturas fechando/vencendo, recorrências importantes, contas vencidas e limites de categoria. todosOsCanais=true inclui os tipos " +
        "que só vão por push/e-mail e os já dispensados. Para dispensar um alerta use dispensar_alerta (tipo + chave).";
    public string InputSchema => """{"type":"object","properties":{"todosOsCanais":{"type":"boolean","description":"Se true, lista todos os tipos ativos em qualquer canal, inclusive dispensados (padrão false = igual à tela)"}},"required":[]}""";

    public async Task<string> ExecuteAsync(string inputJson, ToolContext context, CancellationToken cancellationToken)
    {
        var todos = JsonNode.Parse(string.IsNullOrWhiteSpace(inputJson) ? "{}" : inputJson)?["todosOsCanais"]?.GetValue<bool>() ?? false;
        var alertas = await preferencias.ListarAtivosAsync(context.FamiliaId, context.UsuarioId, somenteTela: !todos, cancellationToken);
        return AgenteJson.Serializar(new { total = alertas.Count, somenteTela = !todos, alertas });
    }
}

/// <summary>Dispensa um alerta do banner da tela inicial (mesmo efeito do botão Dispensar: POST /alertas/ativos/dispensar).</summary>
public sealed class DispensarAlertaTool(PreferenciasAlertaAppService preferencias) : IFinanceTool
{
    public string Name => "dispensar_alerta";
    public string Description =>
        "Dispensa um alerta do banner da tela inicial, como o botão Dispensar: ele some da tela (e de buscar_alertas) para o usuário. " +
        "Informe tipo e chave exatamente como vieram em buscar_alertas.";
    public string InputSchema => """
        {
          "type": "object",
          "properties": {
            "tipo":  { "type": "string", "description": "Tipo do alerta (campo tipo de buscar_alertas)" },
            "chave": { "type": "string", "description": "Chave do alerta (campo chave de buscar_alertas)" }
          },
          "required": ["tipo", "chave"]
        }
        """;

    public async Task<string> ExecuteAsync(string inputJson, ToolContext context, CancellationToken cancellationToken)
    {
        var input = JsonNode.Parse(string.IsNullOrWhiteSpace(inputJson) ? "{}" : inputJson);
        var tipo = input?["tipo"]?.GetValue<string>() ?? string.Empty;
        var chave = input?["chave"]?.GetValue<string>() ?? string.Empty;
        if (tipo.Length is 0 or > 50) throw new ArgumentException("Informe o tipo do alerta (até 50 caracteres).");
        if (chave.Length > 150) throw new ArgumentException("chave deve ter até 150 caracteres.");
        await preferencias.DispensarAsync(context.UsuarioId, new DispensarAlertaRequest(tipo, chave), cancellationToken);
        return AgenteJson.Serializar(new { sucesso = true, tipo, chave = chave.Trim(), mensagem = "Alerta dispensado da tela inicial." });
    }
}

/// <summary>Configuração de alertas do usuário (tipos, canais, antecedências, horários e fuso). Somente leitura.</summary>
public sealed class BuscarConfiguracaoAlertasTool(PreferenciasAlertaAppService preferencias) : IFinanceTool
{
    public string Name => "buscar_configuracao_alertas";
    public string Description =>
        "Mostra a configuração de alertas do usuário: para cada tipo, se está ativo, os canais (push, email, tela inicial) e as " +
        "antecedências em dias; os horários de envio do dia (HH:mm), o fuso e o e-mail de destino. Também lista as recorrências " +
        "e se estão marcadas para avisar. Para alterar, use atualizar_configuracao_alertas.";
    public string InputSchema => """{"type":"object","properties":{},"required":[]}""";

    public async Task<string> ExecuteAsync(string inputJson, ToolContext context, CancellationToken cancellationToken)
    {
        var configuracao = await preferencias.ObterAsync(context.FamiliaId, context.UsuarioId, cancellationToken);
        return AgenteJson.Serializar(new { configuracao, tiposDisponiveis = TipoAlerta.Todos.Select(t => t.Codigo) });
    }
}

/// <summary>
/// Altera a configuração de alertas do usuário (parcial: só o que vier muda) e a marca "avisar" de
/// recorrências. Passa pelo protocolo de confirmação (escrita) com simulação prévia.
/// </summary>
public sealed class AtualizarConfiguracaoAlertasTool(PreferenciasAlertaAppService preferencias) : IFinanceTool, IFerramentaComSimulacaoPrevia
{
    public string Name => "atualizar_configuracao_alertas";
    public string Description =>
        "Altera a configuração de alertas do usuário. Tudo é opcional e só o que for informado muda: horariosEnvio (lista HH:mm, " +
        "no fuso), fusoHorario (IANA, ex.: America/Sao_Paulo), emailDestinatario, tipos (por tipo: ativo, push, email, tela, " +
        "antecedenciasDias) e recorrencias (marcar/desmarcar \"avisar\" em recorrências importantes, ex.: DAS, honorários). " +
        "Tipos: " + string.Join(", ", TipoAlerta.Todos.Select(t => t.Codigo)) + ".";
    public string InputSchema => """
        {
          "type": "object",
          "properties": {
            "horariosEnvio": { "type": "array", "items": { "type": "string" }, "description": "Horários do dia, HH:mm (ex.: [\"07:00\",\"18:00\"])" },
            "fusoHorario": { "type": "string", "description": "Fuso IANA (padrão America/Sao_Paulo)" },
            "emailDestinatario": { "type": "string", "description": "E-mail que recebe os alertas por e-mail" },
            "tipos": {
              "type": "array",
              "items": {
                "type": "object",
                "properties": {
                  "tipo": { "type": "string", "description": "Código do tipo de alerta" },
                  "ativo": { "type": "boolean" },
                  "push": { "type": "boolean" },
                  "email": { "type": "boolean" },
                  "tela": { "type": "boolean", "description": "Aviso na tela inicial" },
                  "antecedenciasDias": { "type": "array", "items": { "type": "integer" }, "description": "Ex.: [0,1] = hoje e amanhã" }
                },
                "required": ["tipo"]
              }
            },
            "recorrencias": {
              "type": "array",
              "items": {
                "type": "object",
                "properties": {
                  "recorrenciaId": { "type": "string" },
                  "avisar": { "type": "boolean" }
                },
                "required": ["recorrenciaId", "avisar"]
              }
            }
          },
          "required": []
        }
        """;

    public async Task<string> ExecuteAsync(string inputJson, ToolContext context, CancellationToken cancellationToken)
    {
        JsonObject entrada;
        try
        {
            entrada = JsonNode.Parse(string.IsNullOrWhiteSpace(inputJson) ? "{}" : inputJson) as JsonObject ?? [];
        }
        catch (JsonException)
        {
            return ErroFerramenta.Criar(CodigoErroFerramenta.EntradaInvalida, "Argumentos inválidos (JSON).");
        }

        var atual = await preferencias.ObterAsync(context.FamiliaId, context.UsuarioId, cancellationToken);
        var tiposAtuais = atual.Tipos.ToDictionary(t => t.Tipo, StringComparer.Ordinal);

        var tipos = atual.Tipos
            .Select(t => new SalvarPreferenciaTipoAlertaRequest(t.Tipo, t.Ativo, t.Push, t.Email, t.Tela, t.AntecedenciasDias))
            .ToList();
        foreach (var item in entrada["tipos"]?.AsArray() ?? [])
        {
            var codigo = item?["tipo"]?.GetValue<string>();
            var definicao = TipoAlerta.Obter(codigo);
            if (definicao is null || !tiposAtuais.TryGetValue(definicao.Codigo, out var t))
            {
                return ErroFerramenta.Criar(CodigoErroFerramenta.EntradaInvalida, $"Tipo de alerta desconhecido: {codigo}.", campo: "tipos",
                    opcoes: TipoAlerta.Todos.Select(x => new OpcaoSugerida(x.Codigo, x.Nome)).ToList());
            }

            var indice = tipos.FindIndex(x => x.Tipo == definicao.Codigo);
            tipos[indice] = new SalvarPreferenciaTipoAlertaRequest(
                definicao.Codigo,
                item!["ativo"]?.GetValue<bool>() ?? t.Ativo,
                item["push"]?.GetValue<bool>() ?? t.Push,
                item["email"]?.GetValue<bool>() ?? t.Email,
                item["tela"]?.GetValue<bool>() ?? t.Tela,
                item["antecedenciasDias"] is JsonArray dias ? dias.Select(d => d!.GetValue<int>()).ToList() : t.AntecedenciasDias);
        }

        var horarios = entrada["horariosEnvio"] is JsonArray h
            ? h.Select(x => x?.GetValue<string>() ?? string.Empty).ToList()
            : atual.HorariosEnvio.ToList();
        var request = new SalvarPreferenciasAlertaRequest(
            entrada.ContainsKey("emailDestinatario") ? entrada["emailDestinatario"]?.GetValue<string>() : atual.EmailDestinatario,
            horarios,
            entrada["fusoHorario"]?.GetValue<string>() ?? atual.FusoHorario,
            tipos);

        var salvo = await preferencias.SalvarAsync(context.FamiliaId, context.UsuarioId, request, cancellationToken);

        var recorrenciasAlteradas = 0;
        foreach (var item in entrada["recorrencias"]?.AsArray() ?? [])
        {
            if (!Guid.TryParse(item?["recorrenciaId"]?.GetValue<string>(), out var id))
                throw new ApplicationValidationException("Um ou mais campos são inválidos.",
                    new Dictionary<string, string[]> { ["recorrencias"] = ["recorrenciaId inválido."] });
            if (!await preferencias.DefinirAvisoRecorrenciaAsync(context.FamiliaId, id, item!["avisar"]?.GetValue<bool>() ?? false, cancellationToken))
                return RespostaFerramenta.NaoEncontrado("recorrenciaId", $"Recorrência {id} não encontrada.");
            recorrenciasAlteradas++;
        }

        return RespostaFerramenta.Sucesso(
            recorrenciasAlteradas > 0
                ? $"Configuração de alertas salva ({recorrenciasAlteradas} recorrência(s) atualizada(s))."
                : "Configuração de alertas salva.",
            salvo);
    }
}
