using System.Text.Json;
using System.Text.Json.Nodes;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.FinanceAI;
using ControleFinanceiro.Application.FinanceAI.Agente;
using ControleFinanceiro.Application.FinanceAI.Manual;
using ControleFinanceiro.Application.FinanceAI.Tools;
using ControleFinanceiro.Domain.Identidade;
using ControleFinanceiro.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Api.Mcp;

/// <summary>
/// Servidor MCP (Model Context Protocol) sem estado: expõe as mesmas
/// ferramentas do assistente (com resolução de nomes, erros estruturados e
/// operações com confirmação) para agentes externos — Claude, Cursor, n8n…
/// O transporte é JSON-RPC 2.0 sobre HTTP (Streamable HTTP, respostas JSON).
/// </summary>
public sealed class McpServidor(
    IEnumerable<IFinanceTool> ferramentas,
    IExecutorFerramentas executor,
    IAgentFileService fileService,
    IAppDbContext db,
    ICurrentUser currentUser,
    IPapelAgente papelAgente,
    McpLimiteChamadas limiteChamadas,
    ILogger<McpServidor> logger)
{
    /// <summary>Itens por lote JSON-RPC (SEG-15).</summary>
    public const int MaximoItensLote = 20;

    /// <summary>Código JSON-RPC (faixa do servidor) para limite de chamadas excedido.</summary>
    public const int CodigoLimiteExcedido = -32029;

    public const string VersaoProtocoloPadrao = "2025-06-18";

    public static readonly IReadOnlyList<string> VersoesSuportadas = [VersaoProtocoloPadrao, "2025-03-26", "2024-11-05"];

    /// <summary>
    /// Ferramentas que dependem de arquivo anexado ao chat (não existe anexo no MCP).
    /// iniciar_conciliacao_* aceita arquivoBase64 nos argumentos, então roda também no MCP.
    /// </summary>
    public static readonly IReadOnlySet<string> FerramentasSomenteChat = new HashSet<string>(StringComparer.Ordinal)
    {
        "ler_documento_anexo"
    };


    /// <summary>
    /// Instruções entregues no <c>initialize</c>: o núcleo das regras e a diretiva de ler o manual
    /// completo antes de operar. O manual inteiro (centenas de KB) não vai aqui porque clientes MCP
    /// truncam ou descartam instruções longas e ele ocuparia o contexto de toda conversa; ele é
    /// servido pelo recurso <see cref="ManualCompleto.Uri"/> e pela ferramenta consultar_manual.
    /// </summary>
    internal const string Instrucoes =
        "Servidor MCP do Controle Financeiro da família (contas a pagar/receber, cartões e faturas, recorrências, reembolsos, " +
        "transferências, cadastros, planejamento, alertas). OBRIGATÓRIO — ANTES DE QUALQUER OPERAÇÃO, leia o manual completo: " +
        "leia o recurso '" + ManualCompleto.Uri + "' (resources/read) ou, se o seu cliente não lê recursos, chame consultar_manual " +
        "com ferramenta='" + ManualCompleto.Nome + "' e parte=1, 2, 3… até 'proximaParte' vir vazio. Ele traz conceitos, entidades, " +
        "status e transições, regras de negócio, fluxos passo a passo, erros comuns e o catálogo de todas as ferramentas com campos e " +
        "exemplos. Antes de usar pela primeira vez uma ferramenta que grava, chame consultar_manual com 'ferramenta' (e 'secao'); " +
        "conceitos resumidos em consultar_manual com ferramenta='visao_geral'. " +
        "REGRAS ESSENCIAIS: (1) Comece por carregar_contexto; nomes valem no lugar de IDs. (2) TODA ferramenta que grava funciona em " +
        "duas etapas: chame só com o que o usuário informou; 'incompleto' → pergunte o que está em 'faltando'; 'aguardando_confirmacao' " +
        "→ nada foi gravado: mostre o 'resumo' e, após o 'sim' explícito do usuário, repita a chamada com os MESMOS argumentos e o " +
        "código em 'confirmacao' (uso único, 15 min, pelo menos 10 s depois do resumo). Nunca invente nem reutilize códigos. " +
        "(3) Compra no cartão nasce 'Em fatura' e só é quitada pagando a fatura (gerenciar_fatura acao=pagar); compra a partir do dia " +
        "de fechamento vai para a fatura seguinte. (4) Status de conta: Pendente, Vencida, Parcial, Liquidada, Em fatura, Futuro " +
        "(parcela de mês posterior; vira Pendente/Em fatura quando o mês chega) e Cancelada. Conta liquidada não se altera, cancela nem " +
        "exclui: estorne antes. (5) Divisão entre pessoas exige 'modoDivisao': \"unica\" (uma cobrança com cotas; aceita recorrência) × " +
        "\"cada\" (uma conta por pessoa; sem recorrência). (6) Excluir manda para a lixeira (30 dias); 'operacaoId' desfaz em até 60 s " +
        "com desfazer_operacao. (7) Mês fechado (gerenciar_fechamento) não aceita escrita em contas que vencem nele. (8) Erros trazem " +
        "'codigo', 'opcoes' e 'proximoPasso': siga-os e, havendo opções, pergunte ao usuário. Não presuma: o que o usuário não disse e " +
        "o manual não resolve, pergunte.";

    /// <summary>Processa o corpo de um POST. Retorna null quando não há resposta (só notificações).</summary>
    public async Task<JsonNode?> ProcessarAsync(JsonNode? corpo, McpContextoRequisicao requisicao, CancellationToken cancellationToken)
    {
        if (corpo is JsonArray lote)
        {
            if (lote.Count == 0)
                return Erro(null, McpCodigosErro.RequisicaoInvalida, "Lote vazio.");
            if (lote.Count > MaximoItensLote)
                return Erro(null, McpCodigosErro.RequisicaoInvalida, $"Lote com mais de {MaximoItensLote} mensagens.");

            var respostas = new JsonArray();
            foreach (var item in lote)
            {
                if (await ProcessarMensagemAsync(item, requisicao, cancellationToken) is { } resposta)
                    respostas.Add(resposta);
            }

            return respostas.Count == 0 ? null : respostas;
        }

        return await ProcessarMensagemAsync(corpo, requisicao, cancellationToken);
    }

    private async Task<JsonNode?> ProcessarMensagemAsync(JsonNode? mensagem, McpContextoRequisicao requisicao, CancellationToken cancellationToken)
    {
        if (mensagem is not JsonObject objeto || objeto["jsonrpc"]?.ToString() != "2.0")
            return Erro(null, McpCodigosErro.RequisicaoInvalida, "Mensagem JSON-RPC 2.0 inválida.");

        var id = objeto["id"]?.DeepClone();
        var metodo = objeto["method"] is JsonValue valorMetodo && valorMetodo.TryGetValue<string>(out var m) ? m : null;

        // Respostas/notificações do cliente não têm resposta.
        if (metodo is null)
            return id is null ? null : Erro(id, McpCodigosErro.RequisicaoInvalida, "Campo 'method' ausente.");
        if (id is null)
            return null;

        var parametros = objeto["params"] as JsonObject;
        try
        {
            return metodo switch
            {
                "initialize" => Sucesso(id, Inicializar(parametros)),
                "ping" => Sucesso(id, new JsonObject()),
                "tools/list" => Sucesso(id, ListarFerramentas()),
                "tools/call" => await ChamarFerramentaAsync(id, parametros, requisicao, cancellationToken),
                "resources/list" => Sucesso(id, ListarRecursos()),
                "resources/templates/list" => Sucesso(id, new JsonObject { ["resourceTemplates"] = new JsonArray() }),
                "resources/read" => LerRecurso(id, parametros),
                "prompts/list" => Sucesso(id, new JsonObject { ["prompts"] = new JsonArray() }),
                _ => Erro(id, McpCodigosErro.MetodoNaoEncontrado, $"Método '{metodo}' não suportado.")
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Erro ao processar método MCP {Metodo}", metodo);
            return Erro(id, McpCodigosErro.ErroInterno, "Erro interno ao processar a requisição.");
        }
    }

    internal static JsonObject Inicializar(JsonObject? parametros)
    {
        var solicitada = parametros?["protocolVersion"]?.ToString();
        var versao = solicitada is not null && VersoesSuportadas.Contains(solicitada) ? solicitada : VersaoProtocoloPadrao;

        return new JsonObject
        {
            ["protocolVersion"] = versao,
            ["capabilities"] = new JsonObject
            {
                ["tools"] = new JsonObject { ["listChanged"] = false },
                ["resources"] = new JsonObject { ["subscribe"] = false, ["listChanged"] = false }
            },
            ["serverInfo"] = new JsonObject
            {
                ["name"] = "controle-financeiro",
                ["title"] = "Controle Financeiro",
                ["version"] = typeof(McpServidor).Assembly.GetName().Version?.ToString(3) ?? "1.0.0"
            },
            ["instructions"] = Instrucoes
        };
    }

    /// <summary>Código JSON-RPC do MCP para recurso inexistente.</summary>
    public const int CodigoRecursoNaoEncontrado = -32002;

    internal static JsonObject ListarRecursos() => new()
    {
        ["resources"] = new JsonArray
        {
            new JsonObject
            {
                ["uri"] = ManualCompleto.Uri,
                ["name"] = ManualCompleto.Nome,
                ["title"] = "Manual completo do Controle Financeiro",
                ["description"] = "Leia antes de qualquer operação: conceitos, entidades, status, regras de negócio, fluxos, " +
                    "endpoints REST e o catálogo de todas as ferramentas MCP com campos e exemplos.",
                ["mimeType"] = ManualCompleto.MimeType,
                ["size"] = System.Text.Encoding.UTF8.GetByteCount(ManualCompleto.Texto),
                ["annotations"] = new JsonObject
                {
                    ["audience"] = new JsonArray { "assistant", "user" },
                    ["priority"] = 1.0
                }
            }
        }
    };

    internal static JsonObject LerRecurso(JsonNode id, JsonObject? parametros)
    {
        var uri = parametros?["uri"] is JsonValue valorUri && valorUri.TryGetValue<string>(out var u) ? u : null;
        if (string.IsNullOrWhiteSpace(uri))
            return Erro(id, McpCodigosErro.ParametrosInvalidos, "Parâmetro 'uri' é obrigatório.");
        if (!string.Equals(uri, ManualCompleto.Uri, StringComparison.OrdinalIgnoreCase))
            return Erro(id, CodigoRecursoNaoEncontrado, $"Recurso '{uri}' não existe. Use '{ManualCompleto.Uri}'.");

        return Sucesso(id, new JsonObject
        {
            ["contents"] = new JsonArray
            {
                new JsonObject
                {
                    ["uri"] = ManualCompleto.Uri,
                    ["mimeType"] = ManualCompleto.MimeType,
                    ["text"] = ManualCompleto.Texto
                }
            }
        });
    }

    private JsonObject ListarFerramentas()
    {
        var lista = new JsonArray();
        foreach (var ferramenta in Disponiveis().OrderBy(f => f.Name, StringComparer.Ordinal))
        {
            // CC-04: a mesma lista de permissão do executor decide leitura/escrita (não o prefixo
            // do nome). Toda escrita pode alterar dados existentes, então é marcada destrutiva.
            var somenteLeitura = FerramentasSomenteLeitura.Contem(ferramenta.Name);
            lista.Add(new JsonObject
            {
                ["name"] = ferramenta.Name,
                ["description"] = ConfirmacaoEscrita.Descricao(ferramenta),
                ["inputSchema"] = Esquema(ConfirmacaoEscrita.Schema(ferramenta)),
                ["annotations"] = new JsonObject
                {
                    ["readOnlyHint"] = somenteLeitura,
                    ["destructiveHint"] = !somenteLeitura,
                    ["openWorldHint"] = false
                }
            });
        }

        return new JsonObject { ["tools"] = lista };
    }

    /// <summary>
    /// Intervalo mínimo entre o resumo (<c>aguardando_confirmacao</c>) e a chamada que confirma.
    /// É o tempo de o usuário ler o resumo e responder; chamadas seguidas do modelo não confirmam.
    /// </summary>
    public static readonly TimeSpan EsperaMinimaConfirmacao = TimeSpan.FromSeconds(10);

    private async Task<JsonObject> ChamarFerramentaAsync(JsonNode id, JsonObject? parametros, McpContextoRequisicao requisicao, CancellationToken cancellationToken)
    {
        var nome = parametros?["name"] is JsonValue valorNome && valorNome.TryGetValue<string>(out var n) ? n : null;
        if (string.IsNullOrWhiteSpace(nome))
            return Erro(id, McpCodigosErro.ParametrosInvalidos, "Parâmetro 'name' é obrigatório.");

        var ferramenta = Disponiveis().FirstOrDefault(f => f.Name == nome);
        if (ferramenta is null)
            return Erro(id, McpCodigosErro.ParametrosInvalidos, $"Ferramenta '{nome}' não existe.");

        var argumentos = parametros!["arguments"];
        if (argumentos is not null and not JsonObject)
            return Erro(id, McpCodigosErro.ParametrosInvalidos, "'arguments' deve ser um objeto.");

        var contexto = await CriarContextoAsync(requisicao, cancellationToken);
        if (contexto is null)
            return Erro(id, McpCodigosErro.ParametrosInvalidos, "Credencial sem família associada.");

        if (!limiteChamadas.TentarConsumir($"{contexto.FamiliaId}:{currentUser.UserId}"))
            return Erro(id, CodigoLimiteExcedido,
                $"Limite de {Configuration.RateLimitPolicies.ChamadasMcpPorMinuto} chamadas de ferramenta por minuto atingido. Aguarde e tente de novo.");

        var resultado = await executor.ExecutarAsync(ferramenta, argumentos?.ToJsonString() ?? "{}", contexto, cancellationToken);

        var conteudo = new JsonArray { new JsonObject { ["type"] = "text", ["text"] = resultado.Saida } };
        foreach (var arquivo in contexto.ArquivosGerados)
        {
            conteudo.Add(new JsonObject
            {
                ["type"] = "resource_link",
                ["uri"] = requisicao.UrlAbsoluta(arquivo.Url),
                ["name"] = arquivo.Nome,
                ["mimeType"] = arquivo.MimeType
            });
        }

        var resposta = new JsonObject
        {
            ["content"] = conteudo,
            ["isError"] = !resultado.Sucesso
        };
        if (AgenteJson.TentarObjeto(resultado.Saida) is { } estruturado)
            resposta["structuredContent"] = estruturado;

        return Sucesso(id, resposta);
    }

    private async Task<ToolContext?> CriarContextoAsync(McpContextoRequisicao requisicao, CancellationToken cancellationToken)
    {
        if (currentUser.FamiliaId is not { } familiaId)
            return null;

        db.DefinirFamiliaCorrente(familiaId);

        var usuarioId = Guid.TryParse(currentUser.UserId, out var u) ? u : Guid.Empty;
        var papel = await papelAgente.ResolverAsync(familiaId, usuarioId, cancellationToken);

        var nomeFamilia = await db.Familias.AsNoTracking()
            .Where(f => f.Id == familiaId)
            .Select(f => f.Nome)
            .FirstOrDefaultAsync(cancellationToken) ?? "Família";

        // R2-BE-34: o lote inteiro é um turno só e a confirmação exige um intervalo desde o
        // resumo, para o modelo cliente não confirmar a própria escrita em chamadas seguidas.
        return new ToolContext(familiaId, usuarioId, papel, nomeFamilia, FileService: fileService)
        {
            TurnoId = requisicao.TurnoId,
            EsperaMinimaConfirmacao = EsperaMinimaConfirmacao,
            EscopoApiKey = currentUser.AutenticadoPorApiKey ? currentUser.EscopoApiKey : null
        };
    }

    /// <inheritdoc cref="PapelAgente.PapelDaCredencial"/>
    public static PapelFamilia PapelDaCredencial(string? papel) => PapelAgente.PapelDaCredencial(papel);

    private IEnumerable<IFinanceTool> Disponiveis() =>
        ferramentas.Where(f => !FerramentasSomenteChat.Contains(f.Name));

    private static JsonNode Esquema(string inputSchema)
    {
        try
        {
            if (JsonNode.Parse(inputSchema) is JsonObject esquema)
            {
                esquema["type"] ??= "object";
                return esquema;
            }
        }
        catch (JsonException)
        {
            // Esquema inválido não deve derrubar a listagem inteira.
        }

        return new JsonObject { ["type"] = "object" };
    }

    internal static JsonObject Sucesso(JsonNode id, JsonNode resultado) => new()
    {
        ["jsonrpc"] = "2.0",
        ["id"] = id.DeepClone(),
        ["result"] = resultado
    };

    internal static JsonObject Erro(JsonNode? id, int codigo, string mensagem) => new()
    {
        ["jsonrpc"] = "2.0",
        ["id"] = id?.DeepClone(),
        ["error"] = new JsonObject { ["code"] = codigo, ["message"] = mensagem }
    };
}

public static class McpCodigosErro
{
    public const int ErroParse = -32700;
    public const int RequisicaoInvalida = -32600;
    public const int MetodoNaoEncontrado = -32601;
    public const int ParametrosInvalidos = -32602;
    public const int ErroInterno = -32603;
}

/// <summary>Dados do transporte HTTP necessários ao servidor (ex.: montar links absolutos).</summary>
public sealed record McpContextoRequisicao(string UrlBase)
{
    /// <summary>Uma requisição HTTP (inclusive em lote) é um único turno para a confirmação de escrita.</summary>
    public Guid TurnoId { get; } = Guid.NewGuid();

    public string UrlAbsoluta(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out _) ? url : UrlBase.TrimEnd('/') + "/" + url.TrimStart('/');
}
