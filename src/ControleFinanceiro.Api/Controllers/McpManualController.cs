using ControleFinanceiro.Api.Mcp;
using ControleFinanceiro.Application.FinanceAI.Manual;
using ControleFinanceiro.Application.FinanceAI.Tools;
using ControleFinanceiro.Contracts.Errors;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ControleFinanceiro.Api.Controllers;

/// <summary>
/// Manual do MCP para a tela "Manual do MCP": o mesmo conteúdo da ferramenta consultar_manual
/// (índice por grupo, manual de cada ferramenta com os campos gerados do schema e a visão geral).
/// Somente leitura; vale para qualquer papel da família.
/// </summary>
[ApiController]
[ControleFinanceiro.Api.Filters.PermiteVisualizador]
[ControleFinanceiro.Api.Filters.SemOperacaoDesfazivel]
[Authorize]
[Route("api/v1/mcp/manual")]
public sealed class McpManualController(IEnumerable<IFinanceTool> ferramentas) : ApiControllerBase
{
    private IEnumerable<IFinanceTool> DoMcp() =>
        ferramentas.Where(f => !McpServidor.FerramentasSomenteChat.Contains(f.Name));

    [HttpGet]
    [ProducesResponseType(typeof(IndiceManual), StatusCodes.Status200OK)]
    public ActionResult<IndiceManual> Indice() => Ok(ManualMcp.Indice(DoMcp()));

    /// <summary>Manual completo do sistema em markdown (o mesmo do recurso MCP manual://completo).</summary>
    [HttpGet("completo")]
    [Produces(ManualCompleto.MimeType)]
    [ProducesResponseType(typeof(string), StatusCodes.Status200OK)]
    public ContentResult Completo() => Content(ManualCompleto.Texto, ManualCompleto.MimeType + "; charset=utf-8");

    [HttpGet("{ferramenta}")]
    [ProducesResponseType(typeof(ManualFerramenta), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status404NotFound)]
    public ActionResult<ManualFerramenta> Ferramenta(string ferramenta)
    {
        if (string.Equals(ferramenta, ConteudoManual.VisaoGeral, StringComparison.OrdinalIgnoreCase))
            return ManualMcp.VisaoGeral() is { } visao ? Ok(visao) : NotFoundResponse("Visão geral não encontrada.");

        var encontrada = DoMcp().FirstOrDefault(f => string.Equals(f.Name, ferramenta, StringComparison.OrdinalIgnoreCase));
        return encontrada is null
            ? NotFoundResponse($"Ferramenta '{ferramenta}' não existe no MCP.")
            : Ok(ManualMcp.Montar(encontrada));
    }
}
