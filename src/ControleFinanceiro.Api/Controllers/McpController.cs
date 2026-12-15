using System.Text.Json;
using System.Text.Json.Nodes;
using ControleFinanceiro.Api.Configuration;
using ControleFinanceiro.Api.Mcp;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace ControleFinanceiro.Api.Controllers;

/// <summary>
/// Endpoint MCP (Streamable HTTP sem sessão, respostas application/json).
/// Autenticação: JWT do app ou API key (X-Api-Key ou Authorization: Bearer cfk_…).
/// Fica fora do OpenAPI: o contrato é o do protocolo MCP.
/// </summary>
[ApiController]
[ControleFinanceiro.Api.Filters.PermiteVisualizador]
[ControleFinanceiro.Api.Filters.SemOperacaoDesfazivel]
[Authorize]
[Route("api/v1/mcp")]
[ApiExplorerSettings(IgnoreApi = true)]
public sealed class McpController(McpServidor servidor, IConfiguration configuration) : ControllerBase
{
    private const int TamanhoMaximoCorpo = 1_048_576;

    [HttpPost]
    [EnableRateLimiting(RateLimitPolicies.McpPolicy)]
    [RequestSizeLimit(TamanhoMaximoCorpo)]
    public async Task<IActionResult> Post(CancellationToken cancellationToken)
    {
        // Proteção contra DNS rebinding exigida pela especificação do transporte HTTP.
        if (!OrigemPermitida())
            return StatusCode(StatusCodes.Status403Forbidden);

        if (Request.Headers.TryGetValue("MCP-Protocol-Version", out var versao)
            && !string.IsNullOrWhiteSpace(versao)
            && !McpServidor.VersoesSuportadas.Contains(versao.ToString()))
        {
            return BadRequest(McpServidor.Erro(null, McpCodigosErro.RequisicaoInvalida,
                $"Versão do protocolo não suportada: {versao}. Suportadas: {string.Join(", ", McpServidor.VersoesSuportadas)}."));
        }

        if (Request.ContentType is null || !Request.ContentType.StartsWith("application/json", StringComparison.OrdinalIgnoreCase))
            return StatusCode(StatusCodes.Status415UnsupportedMediaType);

        JsonNode? corpo;
        try
        {
            corpo = await JsonNode.ParseAsync(Request.Body, cancellationToken: cancellationToken);
        }
        catch (JsonException)
        {
            return Json(McpServidor.Erro(null, McpCodigosErro.ErroParse, "JSON inválido."));
        }

        var resposta = await servidor.ProcessarAsync(corpo, new McpContextoRequisicao($"{Request.Scheme}://{Request.Host}{Request.PathBase}"), cancellationToken);
        return resposta is null ? StatusCode(StatusCodes.Status202Accepted) : Json(resposta);
    }

    /// <summary>Sem stream SSE iniciado pelo servidor e sem sessão: GET/DELETE não são suportados.</summary>
    [HttpGet]
    [HttpDelete]
    public IActionResult MetodoNaoPermitido()
    {
        Response.Headers.Allow = "POST";
        return StatusCode(StatusCodes.Status405MethodNotAllowed);
    }

    private ContentResult Json(JsonNode node) => new()
    {
        Content = node.ToJsonString(Application.FinanceAI.Agente.AgenteJson.Opcoes),
        ContentType = "application/json; charset=utf-8",
        StatusCode = StatusCodes.Status200OK
    };

    private bool OrigemPermitida()
    {
        var origem = Request.Headers.Origin.ToString();
        if (string.IsNullOrWhiteSpace(origem))
            return true;

        var permitidas = configuration.GetSection(CorsOptions.SectionName).Get<CorsOptions>()?.AllowedOrigins
            ?? new CorsOptions().AllowedOrigins;
        return permitidas.Any(p => string.Equals(p.Trim().TrimEnd('/'), origem.TrimEnd('/'), StringComparison.OrdinalIgnoreCase));
    }
}
