using System.Text.Json;
using System.Text.Json.Serialization;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.FinanceAI;
using ControleFinanceiro.Contracts.Errors;
using ControleFinanceiro.Contracts.FinanceAI;
using ControleFinanceiro.Domain.FinanceAI;
using ControleFinanceiro.Infrastructure.FinanceAI;
using ControleFinanceiro.SharedKernel.Abstractions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Api.Controllers;

/// <summary>
/// Fila do provedor "Muse": o worker Muse (externo, autenticado por X-Api-Key
/// com papel Agente) busca as solicitações pendentes e devolve as respostas.
/// Sem esses endpoints o provedor Muse não funciona.
/// </summary>
[ApiController]
[ControleFinanceiro.Api.Filters.PermiteVisualizador]
[ControleFinanceiro.Api.Filters.PermiteEscopoWorker]
[Authorize]
[EnableRateLimiting("Relaxed")]
[Route("api/v1/agente/muse")]
public sealed class MuseLlmController(
    IAppDbContext db,
    ICurrentUser currentUser,
    IClock clock,
    IConfiguration configuration,
    ILogger<MuseLlmController> logger) : ApiControllerBase
{
    /// <summary>
    /// R2-BE-38: quando configurado, só a API key cujo nome começa com este prefixo opera a fila
    /// (ex.: <c>muse-worker</c>); as demais integrações da família deixam de ler as conversas e de
    /// injetar respostas. Vazio (padrão) mantém o comportamento anterior.
    /// </summary>
    public const string ChavePrefixoNomeWorker = "LlmProvider:Muse:PrefixoNomeChaveWorker";

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    /// <summary>Lote máximo por consulta do worker (PERF-09); as demais saem nas próximas.</summary>
    private const int MaximoPendentesPorConsulta = 10;

    [HttpGet("pendentes")]
    [ProducesResponseType(typeof(IReadOnlyList<MuseSolicitacaoPendenteResponse>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<MuseSolicitacaoPendenteResponse>>> ListarPendentes(
        CancellationToken cancellationToken)
    {
        if (!EhWorkerMuse())
            return Forbid();

        var familiaId = currentUser.FamiliaId!.Value;
        var agora = clock.UtcNow;

        var pendentes = await db.MuseLlmSolicitacoes.AsNoTracking()
            .Where(s => s.FamiliaId == familiaId
                && s.Status == StatusMuseSolicitacao.Pendente
                && s.ExpiraEm > agora)
            .OrderBy(s => s.CriadaEm)
            .ThenBy(s => s.Id)
            .Take(MaximoPendentesPorConsulta)
            .ToListAsync(cancellationToken);

        var resposta = pendentes.Select(s =>
        {
            var request = JsonSerializer.Deserialize<LlmRequest>(s.RequestJson, JsonOpts)
                ?? throw new InvalidOperationException("Solicitação Muse com RequestJson inválido.");
            return new MuseSolicitacaoPendenteResponse(
                s.Id,
                s.FamiliaId,
                request.Tier.ToString(),
                request.SystemPrompt,
                // O worker recebe texto: chamadas/resultados de ferramenta são renderizados
                // (resultados com papel User, como o worker já espera).
                request.Messages.Select(m => new MuseMensagemResponse(
                    (m.Role == LlmRole.ToolResult ? LlmRole.User : m.Role).ToString(),
                    LlmMensagensFormatter.ParaTexto(m))).ToList(),
                request.Tools?.Select(t => new MuseToolResponse(t.Name, t.Description, t.InputSchema)).ToList(),
                s.CriadaEm,
                s.ExpiraEm);
        }).ToList();

        return Ok(resposta);
    }

    [HttpPost("responder")]
    [ProducesResponseType(typeof(MuseSolicitacaoRespostaResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<MuseSolicitacaoRespostaResponse>> Responder(
        [FromBody] ResponderMuseSolicitacaoRequest request,
        CancellationToken cancellationToken)
    {
        if (!EhWorkerMuse())
            return Forbid();

        var familiaId = currentUser.FamiliaId!.Value;

        // Valida o completion antes de tocar no banco: o worker deve devolver
        // um LlmCompletion válido (text/toolCalls/usage/stopReason).
        try
        {
            if (JsonSerializer.Deserialize<LlmCompletion>(request.CompletionJson, JsonOpts) is null)
                return BadRequestResponse("CompletionJson inválido.", "completionJson");
        }
        catch (JsonException)
        {
            return BadRequestResponse("CompletionJson inválido.", "completionJson");
        }

        var solicitacao = await db.MuseLlmSolicitacoes
            .IgnoreQueryFilters()
            .FirstOrDefaultAsync(s => s.Id == request.SolicitacaoId, cancellationToken);

        // 404 também para solicitação de outra família: não vazar existência.
        if (solicitacao is null || solicitacao.FamiliaId != familiaId)
            return NotFoundResponse("Solicitação não encontrada.");

        if (solicitacao.Status != StatusMuseSolicitacao.Pendente)
        {
            return Conflict(new ApiErrorResponse(
                "CONFLICT",
                "A solicitação já foi respondida ou expirou.",
                new Dictionary<string, string[]>(),
                HttpContext.TraceIdentifier));
        }

        solicitacao.MarcarRespondida(request.CompletionJson, clock.UtcNow);
        await db.SaveChangesAsync(cancellationToken);

        logger.LogInformation("Solicitação Muse {SolicitacaoId} respondida pelo worker.", solicitacao.Id);
        return Ok(new MuseSolicitacaoRespostaResponse(
            solicitacao.Id,
            solicitacao.Status.ToString(),
            solicitacao.RespondidaEm!.Value));
    }

    // Worker = autenticado por X-Api-Key com papel Agente. JWT de usuário
    // (mesmo administrador) não opera a fila: o worker é um agente externo
    // que só enxerga as solicitações da família da sua chave.
    private bool EhWorkerMuse()
    {
        if (!string.Equals(User.FindFirst("auth_method")?.Value, "api_key", StringComparison.OrdinalIgnoreCase))
            return false;

        if (currentUser.FamiliaId is null)
            return false;

        // R2-BE-38: só a chave de escopo Worker (ou a Legado com papel Agente) opera a fila;
        // Leitura e Escrita nunca. Desde a chave vinculada ao membro (#314) o papel emitido é o do
        // dono (ex.: Administrador), então para Worker não se exige "Agente". O PapelEscritaFilter
        // continua restringindo a chave Worker à fila: ela nunca vira chave de escrita.
        var escopo = currentUser.EscopoApiKey;
        var ehWorker = Domain.Identidade.EscopoApiKey.EhWorker(escopo);
        if (!ehWorker)
        {
            if (!string.Equals(currentUser.Papel, "Agente", StringComparison.OrdinalIgnoreCase))
                return false;
            if (!Domain.Identidade.EscopoApiKey.EhLegado(escopo))
                return false;
        }

        // Prefixo de nome, quando configurado, vale para Worker e Legado (não amplia permissão).
        var prefixo = configuration[ChavePrefixoNomeWorker];
        return string.IsNullOrWhiteSpace(prefixo)
            || (User.FindFirst(Authentication.ApiKeyAuthenticationHandler.ApiKeyNomeClaim)?.Value ?? string.Empty).StartsWith(prefixo.Trim(), StringComparison.OrdinalIgnoreCase);
    }
}
