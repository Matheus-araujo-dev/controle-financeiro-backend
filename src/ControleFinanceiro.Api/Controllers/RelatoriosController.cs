using ControleFinanceiro.Application.Dashboard;
using ControleFinanceiro.Contracts.Dashboard;
using ControleFinanceiro.Contracts.Errors;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ControleFinanceiro.Api.Controllers;

/// <summary>
/// Relatórios calculados no backend (antes montados só no frontend): DRE doméstica, Alertas inteligentes e
/// aging da Inadimplência. O MCP (buscar_dashboard) chama os mesmos métodos.
/// </summary>
[ApiController]
[Authorize]
[Route("api/v1/relatorios")]
public sealed class RelatoriosController(RelatoriosAppService relatorios) : ApiControllerBase
{
    [HttpGet("dre")]
    [ProducesResponseType(typeof(RelatorioDreResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<RelatorioDreResponse>> ObterDre(
        [FromQuery] RelatorioDreQueryRequest query, CancellationToken cancellationToken) =>
        Ok(await relatorios.ObterDreAsync(query, cancellationToken));

    [HttpGet("alertas-inteligentes")]
    [ProducesResponseType(typeof(RelatorioAlertasInteligentesResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<RelatorioAlertasInteligentesResponse>> ObterAlertasInteligentes(
        [FromQuery] RelatorioAlertasInteligentesQueryRequest query, CancellationToken cancellationToken) =>
        Ok(await relatorios.ObterAlertasInteligentesAsync(query, cancellationToken));

    [HttpGet("inadimplencia")]
    [ProducesResponseType(typeof(RelatorioInadimplenciaResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<RelatorioInadimplenciaResponse>> ObterInadimplencia(
        [FromQuery] RelatorioInadimplenciaQueryRequest query, CancellationToken cancellationToken) =>
        Ok(await relatorios.ObterInadimplenciaAsync(query, cancellationToken));
}
