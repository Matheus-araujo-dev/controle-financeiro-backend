using System.Text.RegularExpressions;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.FinanceAI.Agente;
using ControleFinanceiro.Application.FinanceAI.Agente.Operacoes;
using ControleFinanceiro.Application.FinanceAI.Tools;
using ControleFinanceiro.Domain.FinanceAI;
using ControleFinanceiro.Domain.Identidade;
using ControleFinanceiro.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ControleFinanceiro.Application.FinanceAI;

public sealed class FinanceAgentService(
    ILlmClient llmClient,
    IAppDbContext db,
    ICurrentUser currentUser,
    IEnumerable<IFinanceTool> tools,
    IExecutorFerramentas executor,
    IResumoCadastroPrompt resumoCadastro,
    IAgentFileService fileService,
    ITranscricaoAudioService transcricaoService,
    IOrcamentoAgenteService orcamento,
    IPapelAgente papelAgente,
    IClock clock,
    ILogger<FinanceAgentService> logger) : IFinanceAgentService
{
    private const int MaxToolRounds = 15;

    /// <summary>Quantas vezes uma resposta de texto cortada pelo limite de tokens é continuada (LOG-11).</summary>
    private const int MaximoContinuacoes = 2;

    internal const string StopReasonLimiteTokens = "max_tokens";

    private const string PedidoContinuacao =
        "[Sistema] Sua resposta foi cortada pelo limite de tamanho. Continue exatamente de onde parou, sem repetir o que já escreveu.";

    private const string AvisoFerramentaCortada =
        "[Sistema] A chamada de ferramenta anterior foi cortada pelo limite de tamanho da resposta e NÃO foi executada " +
        "(os argumentos ficaram incompletos). Refaça a chamada em partes menores — por exemplo, divida a lista de itens " +
        "em lotes de até 20 por chamada — ou explique ao usuário o que falta.";

    private const string AvisoRespostaCortada =
        "\n\n[Resposta cortada pelo limite de tamanho. Peça para eu continuar ou detalhar uma parte.]";

    private const string InstrucaoUltimaRodada =
        "\n\nLIMITE DE FERRAMENTAS ATINGIDO NESTA MENSAGEM: responda agora ao usuário, sem chamar ferramentas, " +
        "com o que já foi obtido e o que ficou pendente.";

    /// <summary>Ferramentas que só fazem sentido com um arquivo anexado à mensagem atual.</summary>
    internal static readonly IReadOnlySet<string> FerramentasDeAnexo = new HashSet<string>(StringComparer.Ordinal)
    {
        "ler_documento_anexo",
        "iniciar_conciliacao_fatura",
        "iniciar_conciliacao_bancaria"
    };


    // Alguns modelos incluem blocos de raciocínio (<think>…</think>) na resposta;
    // eles são removidos antes de devolver o texto ao usuário.
    private static readonly Regex ReasoningTagRegex = new(@"<think>[\s\S]*?</think>\s*", RegexOptions.Compiled);

    public Task<AgentResponse> ProcessarAsync(AgentRequest request, CancellationToken cancellationToken) =>
        ProcessarStreamAsync(request, _ => Task.CompletedTask, cancellationToken);

    public async Task<AgentResponse> ProcessarStreamAsync(AgentRequest request, Func<AgentStreamEvent, Task> onEvent, CancellationToken cancellationToken)
    {
        await onEvent(new AgentStreamEvent(AgentStreamEventType.Processando, "Iniciando processamento..."));

        var familiaId = request.FamiliaId
            ?? currentUser.FamiliaId
            ?? throw new InvalidOperationException("Família não identificada.");

        db.DefinirFamiliaCorrente(familiaId);

        var (usuarioId, papel, nomeFamilia) = await ResolverContextoAsync(familiaId, request.UsuarioId, cancellationToken);

        var (mensagemFinal, arquivoAnexoPath) = await TranscreverAudioAsync(request, onEvent, cancellationToken);

        var toolContext = new ToolContext(familiaId, usuarioId, papel, nomeFamilia, arquivoAnexoPath, request.ArquivoAnexoNome, fileService);
        // Sem anexo, as ferramentas que leem o anexo não vão ao modelo (menos tokens por rodada).
        var disponiveis = tools
            .Where(t => arquivoAnexoPath is not null || !FerramentasDeAnexo.Contains(t.Name))
            .ToList();
        var toolMap = disponiveis.ToDictionary(t => t.Name);
        var systemPrompt = FinanceAgentSystemPrompt.Build(nomeFamilia, papel.ToString(), DataReferencia.Hoje(clock),
            await MontarResumoCadastroAsync(cancellationToken));

        var (conversa, isNewConversa, historico) = await CarregarConversaAsync(request, familiaId, usuarioId, cancellationToken);

        // Só as ferramentas do assunto da mensagem (e as já usadas na conversa) vão ao modelo (SEG-08).
        var usadasNaConversa = historico.SelectMany(m => m.ToolCalls ?? []).Select(c => c.ToolName);
        var toolDefs = SelecaoFerramentas.Selecionar(disponiveis, mensagemFinal, usadasNaConversa, arquivoAnexoPath is not null)
            .Select(t => new LlmToolDefinition(t.Name, ConfirmacaoEscrita.Descricao(t), ConfirmacaoEscrita.Schema(t)))
            .ToList();

        var messages = historico;
        var mensagemUsuario = new LlmMessage(LlmRole.User, mensagemFinal);
        if (await CarregarImagemAsync(request.ArquivoAnexoPath, cancellationToken) is { } imagem)
            mensagemUsuario = mensagemUsuario with { ImageBase64 = imagem.Base64, ImageMimeType = imagem.Mime };
        messages.Add(mensagemUsuario);

        var totalTokens = 0;
        var tokensEntradaTurno = 0;
        var tokensSaidaTurno = 0;
        var continuacoes = 0;
        var textoParcial = string.Empty;
        var resposta = string.Empty;
        var toolCallsData = new List<ToolCallRegistro>();
        var instanteBase = clock.UtcNow;

        await onEvent(new AgentStreamEvent(AgentStreamEventType.Processando, "Consultando IA..."));

        try
        {
            for (var round = 0; round < MaxToolRounds; round++)
            {
                // Orçamento diário da família (SEG-08): acima do teto, nenhuma chamada nova ao provedor e
                // a resposta é a mensagem amigável. O consumo de cada chamada é somado pelo LlmComOrcamento.
                if (await orcamento.ExcedidoAsync(familiaId, cancellationToken))
                {
                    logger.LogInformation("Orçamento diário de tokens do agente atingido pela família {FamiliaId}.", familiaId);
                    resposta = OrcamentoAgenteService.MensagemExcedido;
                    await onEvent(new AgentStreamEvent(AgentStreamEventType.Texto, resposta));
                    break;
                }

                var ultimaRodada = round == MaxToolRounds - 1;
                var comImagem = messages.Any(m => m.ImageBase64 is not null);
                var tier = comImagem ? LlmModelTier.Reasoning : LlmModelTier.Fast;
                var llmRequest = new LlmRequest(tier, ultimaRodada ? systemPrompt + InstrucaoUltimaRodada : systemPrompt, messages, toolDefs);
                var completion = await llmClient.CompleteAsync(llmRequest, cancellationToken);
                totalTokens += completion.Usage.InputTokens + completion.Usage.OutputTokens;
                tokensEntradaTurno += completion.Usage.InputTokens;
                tokensSaidaTurno += completion.Usage.OutputTokens;

                // A imagem vai só na primeira rodada: o modelo já extraiu o que precisava, e
                // reenviá-la em cada rodada (no modelo mais caro) multiplica o custo da mensagem.
                if (comImagem)
                    RemoverImagens(messages);

                // LOG-11: resposta cortada pelo limite de tokens não é tratada como final.
                var cortada = completion.StopReason == StopReasonLimiteTokens;
                if (cortada && !ultimaRodada && completion.ToolCalls.Count > 0)
                {
                    // Os argumentos da chamada estão incompletos: não executa e pede para dividir.
                    logger.LogWarning("Chamada de ferramenta cortada pelo limite de tokens ({Ferramentas}); não executada.",
                        string.Join(", ", completion.ToolCalls.Select(c => c.ToolName)));
                    messages.Add(new LlmMessage(LlmRole.Assistant,
                        string.IsNullOrWhiteSpace(completion.Text) ? "[chamada de ferramenta incompleta]" : completion.Text));
                    messages.Add(new LlmMessage(LlmRole.User, AvisoFerramentaCortada));
                    continue;
                }

                if (cortada && !ultimaRodada && continuacoes < MaximoContinuacoes && !string.IsNullOrEmpty(completion.Text))
                {
                    continuacoes++;
                    textoParcial += completion.Text;
                    messages.Add(new LlmMessage(LlmRole.Assistant, completion.Text));
                    messages.Add(new LlmMessage(LlmRole.User, PedidoContinuacao));
                    continue;
                }

                if (completion.ToolCalls.Count == 0 || completion.StopReason == "end_turn" || ultimaRodada)
                {
                    resposta = textoParcial + (completion.Text ?? string.Empty);
                    if (cortada && !string.IsNullOrWhiteSpace(resposta))
                        resposta += AvisoRespostaCortada;
                    if (!string.IsNullOrWhiteSpace(resposta))
                        await onEvent(new AgentStreamEvent(AgentStreamEventType.Texto, resposta));
                    break;
                }

                // Turno do assistente com os tool_use nativos (o modelo vê exatamente o que pediu).
                var chamadas = completion.ToolCalls
                    .Select((c, i) => string.IsNullOrWhiteSpace(c.ToolUseId) ? c with { ToolUseId = $"call_{round}_{i}" } : c)
                    .ToList();
                messages.Add(new LlmMessage(LlmRole.Assistant, completion.Text ?? string.Empty) { ToolCalls = chamadas });

                var primeiraDaRodada = true;
                foreach (var toolCall in chamadas)
                {
                    await onEvent(new AgentStreamEvent(AgentStreamEventType.Ferramenta, toolCall.ToolName));
                    logger.LogDebug("Executando ferramenta {Tool}", toolCall.ToolName);

                    var resultado = toolMap.TryGetValue(toolCall.ToolName, out var tool)
                        ? await executor.ExecutarAsync(tool, toolCall.InputJson, toolContext, cancellationToken)
                        : new ResultadoFerramenta(ErroFerramenta.Criar(
                            CodigoErroFerramenta.FerramentaDesconhecida,
                            $"A ferramenta '{toolCall.ToolName}' não existe.",
                            proximoPasso: "Use apenas as ferramentas disponíveis."), false);

                    var status = resultado.Sucesso ? HistoricoConversa.StatusOk : HistoricoConversa.StatusErro;
                    var id = Guid.CreateVersion7(instanteBase.AddMilliseconds(toolCallsData.Count));
                    // LOG-27: o uso de tokens é da rodada, não de cada chamada; fica só na primeira da rodada.
                    toolCallsData.Add(new ToolCallRegistro(id, toolCall.ToolName, toolCall.InputJson ?? "{}", resultado.Saida, status,
                        primeiraDaRodada ? completion.Usage.InputTokens : 0,
                        primeiraDaRodada ? completion.Usage.OutputTokens : 0));
                    primeiraDaRodada = false;

                    messages.Add(new LlmMessage(LlmRole.ToolResult, resultado.Saida)
                    {
                        ToolUseId = toolCall.ToolUseId,
                        IsError = !resultado.Sucesso
                    });
                }
            }
        }
        catch (Exception ex) when (toolCallsData.Count > 0)
        {
            // INT-41: ferramentas de escrita já gravaram nas rodadas anteriores. Sem salvar a conversa
            // aqui, a mensagem do usuário e a auditoria das chamadas se perderiam e o usuário,
            // repetindo o pedido, duplicaria o lançamento. Salva tudo junto (mesmo instante, que é o que
            // agrupa as chamadas ao turno no histórico) e propaga a falha.
            logger.LogWarning(ex, "Falha no turno do agente depois de {Quantidade} chamada(s) de ferramenta; salvando a conversa.", toolCallsData.Count);
            await SalvarConversaAsync(conversa, isNewConversa, mensagemFinal, request.ExternalMessageId,
                RespostaInterrompida(toolCallsData), toolCallsData, (tokensEntradaTurno, tokensSaidaTurno), CancellationToken.None);
            throw;
        }

        resposta = ReasoningTagRegex.Replace(resposta, string.Empty).Trim();
        if (string.IsNullOrEmpty(resposta))
        {
            resposta = "Não consegui concluir a solicitação. Pode reformular ou tentar novamente?";
            await onEvent(new AgentStreamEvent(AgentStreamEventType.Texto, resposta));
        }

        foreach (var arquivo in toolContext.ArquivosGerados)
            await onEvent(new AgentStreamEvent(AgentStreamEventType.Arquivo, Arquivo: arquivo));

        await SalvarConversaAsync(conversa, isNewConversa, mensagemFinal, request.ExternalMessageId, resposta, toolCallsData,
            (tokensEntradaTurno, tokensSaidaTurno), cancellationToken);

        var result = new AgentResponse(resposta, conversa.Id, totalTokens,
            toolContext.ArquivosGerados.Count > 0 ? toolContext.ArquivosGerados : null);

        await onEvent(new AgentStreamEvent(AgentStreamEventType.Concluido));

        return result;
    }

    private static string RespostaInterrompida(IReadOnlyCollection<ToolCallRegistro> chamadas) =>
        "[Turno interrompido por falha antes da resposta final. Ferramentas já executadas: "
        + string.Join(", ", chamadas.Select(c => $"{c.Nome} ({c.Status})")) + ".]";

    private static void RemoverImagens(List<LlmMessage> messages)
    {
        for (var i = 0; i < messages.Count; i++)
        {
            if (messages[i].ImageBase64 is null)
                continue;

            messages[i] = messages[i] with
            {
                ImageBase64 = null,
                ImageMimeType = null,
                Content = messages[i].Content + "\n\n[A imagem anexada foi analisada na primeira rodada e não é reenviada.]"
            };
        }
    }

    private async Task<string?> MontarResumoCadastroAsync(CancellationToken cancellationToken)
    {
        try
        {
            return await resumoCadastro.MontarAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // O resumo é um atalho; sem ele o agente ainda funciona via carregar_contexto.
            logger.LogWarning(ex, "Falha ao montar o resumo do cadastro para o prompt do agente.");
            return null;
        }
    }

    private async Task<(string Mensagem, string? ArquivoAnexoPath)> TranscreverAudioAsync(
        AgentRequest request, Func<AgentStreamEvent, Task> onEvent, CancellationToken cancellationToken)
    {
        var arquivo = request.ArquivoAnexoPath;
        if (arquivo is null)
            return (request.Mensagem, null);

        var ext = Path.GetExtension(arquivo).ToLowerInvariant();
        if (!LimitesAnexoAgente.ExtensoesAudio.Contains(ext))
            return (request.Mensagem, arquivo);

        // Defesa em profundidade: a API já recusa anexos acima do limite.
        if (!File.Exists(arquivo) || new FileInfo(arquivo).Length > LimitesAnexoAgente.MaximoImagemOuAudioBytes)
            return (request.Mensagem, null);

        await onEvent(new AgentStreamEvent(AgentStreamEventType.Processando, "Transcrevendo áudio..."));
        var audioBytes = await File.ReadAllBytesAsync(arquivo, cancellationToken);
        var mime = ext switch
        {
            ".ogg" or ".opus" => "audio/ogg",
            ".mp3" => "audio/mpeg",
            ".wav" => "audio/wav",
            ".m4a" or ".aac" => "audio/mp4",
            ".flac" => "audio/flac",
            ".webm" => "audio/webm",
            _ => "audio/ogg"
        };

        var transcricao = await transcricaoService.TranscreverAsync(Convert.ToBase64String(audioBytes), mime, cancellationToken);
        if (string.IsNullOrWhiteSpace(transcricao))
            return (request.Mensagem, null);

        return (string.IsNullOrWhiteSpace(request.Mensagem)
            ? $"[Áudio transcrito]: {transcricao}"
            : $"{request.Mensagem}\n\n[Áudio transcrito]: {transcricao}", null);
    }

    private static async Task<(string Base64, string Mime)?> CarregarImagemAsync(string? caminho, CancellationToken cancellationToken)
    {
        if (caminho is null)
            return null;

        var ext = Path.GetExtension(caminho).ToLowerInvariant();
        if (!LimitesAnexoAgente.ExtensoesImagem.Contains(ext) || !File.Exists(caminho))
            return null;

        // Defesa em profundidade: a API já recusa anexos acima do limite.
        if (new FileInfo(caminho).Length > LimitesAnexoAgente.MaximoImagemOuAudioBytes)
            return null;

        var bytes = await File.ReadAllBytesAsync(caminho, cancellationToken);
        var mime = ext switch
        {
            ".png" => "image/png",
            ".gif" => "image/gif",
            ".webp" => "image/webp",
            ".bmp" => "image/bmp",
            _ => "image/jpeg"
        };
        return (Convert.ToBase64String(bytes), mime);
    }

    private async Task<(AiConversa Conversa, bool Nova, List<LlmMessage> Historico)> CarregarConversaAsync(
        AgentRequest request, Guid familiaId, Guid usuarioId, CancellationToken cancellationToken)
    {
        if (request.ConversaId is { } conversaId)
        {
            var existente = await db.AiConversas
                .AsNoTracking()
                .FirstOrDefaultAsync(c => c.Id == conversaId, cancellationToken);

            // Uma conversa só continua para o próprio dono (o tenant já é filtrado pelo DbContext).
            // Credencial sem usuário (Guid.Empty) só continua conversas também sem usuário (SEG-14).
            if (existente is not null && existente.UsuarioId == usuarioId)
            {
                // Só as últimas mensagens (PERF-03): o histórico enviado usa no máximo MaximoMensagens;
                // a folga cobre mensagens vazias ou de outro papel descartadas pela montagem.
                var recentes = await db.AiMensagens.AsNoTracking()
                    .Where(m => m.ConversaId == conversaId)
                    .OrderByDescending(m => m.CreatedAtUtc)
                    .Take(HistoricoConversa.MaximoMensagens * 2)
                    .ToListAsync(cancellationToken);
                var corte = HistoricoConversa.InicioTurnosComFerramentas(recentes);
                var chamadas = corte is { } desde
                    ? await db.AiToolCalls.AsNoTracking()
                        .Where(t => t.ConversaId == conversaId && t.CreatedAtUtc >= desde)
                        .ToListAsync(cancellationToken)
                    : [];
                return (existente, false, HistoricoConversa.Montar(recentes, chamadas));
            }
        }

        return (AiConversa.Criar(familiaId, usuarioId, request.Canal, request.ContatoExterno), true, []);
    }

    private async Task SalvarConversaAsync(
        AiConversa conversa,
        bool isNewConversa,
        string mensagem,
        string? externalMessageId,
        string resposta,
        List<ToolCallRegistro> toolCallsData,
        (int Entrada, int Saida) consumo,
        CancellationToken cancellationToken)
    {
        // Ferramentas de escrita já gravaram (e o executor limpou o ChangeTracker); aqui só entram as
        // entidades da conversa. As chamadas apontam para a resposta do assistente do turno (LOG-28) e o
        // consumo de tokens do turno fica nessa resposta (LOG-27).
        db.LimparChangeTracker();
        try
        {
            if (isNewConversa)
            {
                conversa.AdicionarMensagem("user", mensagem, externalMessageId);
                var assistente = conversa.AdicionarMensagem("assistant", resposta);
                assistente.RegistrarConsumo(consumo.Entrada, consumo.Saida);
                foreach (var tc in toolCallsData)
                    conversa.RegistrarToolCall(tc.Nome, tc.Input, tc.Output, tc.Status, tc.InTokens, tc.OutTokens, tc.Id, assistente.Id);
                db.AiConversas.Add(conversa);
            }
            else
            {
                db.AiMensagens.Add(AiMensagem.Criar(conversa.Id, "user", mensagem, externalMessageId));
                var assistente = AiMensagem.Criar(conversa.Id, "assistant", resposta);
                assistente.RegistrarConsumo(consumo.Entrada, consumo.Saida);
                db.AiMensagens.Add(assistente);
                foreach (var tc in toolCallsData)
                    db.AiToolCalls.Add(AiToolCall.Criar(conversa.Id, tc.Nome, tc.Input, tc.Output, tc.Status, tc.InTokens, tc.OutTokens, tc.Id, assistente.Id));
            }

            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex)
        {
            logger.LogWarning(ex,
                "Falha ao salvar conversa {ConversaId}; tentando salvar apenas as mensagens.",
                conversa.Id);
            // INT-41: as chamadas não vão no retry; fica o rastro do que o agente executou.
            foreach (var tc in toolCallsData)
                logger.LogError("Chamada de ferramenta não gravada na conversa {ConversaId}: {Ferramenta} ({Status}), id {ToolCallId}",
                    conversa.Id, tc.Nome, tc.Status, tc.Id);

            try
            {
                db.LimparChangeTracker();
                if (isNewConversa)
                {
                    var nova = AiConversa.Criar(conversa.FamiliaId, conversa.UsuarioId, conversa.Canal, conversa.ContatoExterno);
                    nova.AdicionarMensagem("user", mensagem, externalMessageId);
                    nova.AdicionarMensagem("assistant", resposta);
                    db.AiConversas.Add(nova);
                }
                else
                {
                    db.AiMensagens.Add(AiMensagem.Criar(conversa.Id, "user", mensagem, externalMessageId));
                    db.AiMensagens.Add(AiMensagem.Criar(conversa.Id, "assistant", resposta));
                }

                await db.SaveChangesAsync(cancellationToken);
            }
            catch (Exception retryEx) when (retryEx is not OperationCanceledException)
            {
                logger.LogError(retryEx,
                    "Retry falhou ao salvar conversa {ConversaId}. Tipo: {ExType}",
                    conversa.Id, retryEx.GetType().Name);
            }
        }
    }

    private async Task<(Guid UsuarioId, PapelFamilia Papel, string NomeFamilia)> ResolverContextoAsync(
        Guid familiaId, Guid? usuarioIdOverride, CancellationToken ct)
    {
        // JWT sub = usuario.Id (GUID) — ver JwtTokenService
        Guid.TryParse(currentUser.UserId, out var usuarioIdHttp);
        var usuarioId = usuarioIdOverride ?? usuarioIdHttp;

        var papel = await papelAgente.ResolverAsync(familiaId, usuarioId, ct);

        var nomeFamilia = await db.Familias
            .AsNoTracking()
            .Where(f => f.Id == familiaId)
            .Select(f => f.Nome)
            .FirstOrDefaultAsync(ct) ?? "Família";

        return (usuarioId, papel, nomeFamilia);
    }

    private sealed record ToolCallRegistro(Guid Id, string Nome, string Input, string Output, string Status, int InTokens, int OutTokens);
}
