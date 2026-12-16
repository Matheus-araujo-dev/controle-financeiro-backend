using ControleFinanceiro.Application.Auditoria;
using ControleFinanceiro.Contracts.Auditoria;
using ControleFinanceiro.Contracts.Errors;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ControleFinanceiro.Api.Controllers;

/// <summary>
/// Trilha de auditoria da família: histórico de uma entidade (qualquer membro) e consulta geral com
/// filtros (só administradores). Autores, cadastros e entidades vêm pelo nome, nunca pelo id.
/// </summary>
[ApiController]
[Authorize]
[Route("api/v1/auditoria")]
public sealed class AuditoriaController(AuditoriaQueryService service) : ApiControllerBase
{
    /// <summary>
    /// Consulta geral, mais recente primeiro. Filtros: tipo de entidade, período (datas locais,
    /// inclusivas), autor (membro ou API key), origem (Tela, Mcp, ImportacaoFatura…) e ação
    /// (criacao, edicao, exclusao).
    /// </summary>
    [HttpGet]
    [ControleFinanceiro.Api.Filters.ApenasAdministrador]
    [ProducesResponseType(typeof(AuditoriaListResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<AuditoriaListResponse>> Consultar(
        [FromQuery] string? tipo,
        [FromQuery] DateOnly? de,
        [FromQuery] DateOnly? ate,
        [FromQuery] Guid? autorId,
        [FromQuery] string? origem,
        [FromQuery] string? acao,
        CancellationToken cancellationToken,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 25) =>
        Ok(await service.ConsultarAsync(new ConsultaAuditoria(tipo, de, ate, autorId, origem, acao, page, pageSize), cancellationToken));

    /// <summary>Opções dos filtros: tipos de entidade, origens, ações e autores (membros e API keys).</summary>
    [HttpGet("opcoes")]
    [ControleFinanceiro.Api.Filters.ApenasAdministrador]
    [ProducesResponseType(typeof(AuditoriaOpcoesResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<AuditoriaOpcoesResponse>> Opcoes(CancellationToken cancellationToken) =>
        Ok(await service.ObterOpcoesAsync(cancellationToken));

    /// <summary>Histórico de uma entidade (contas-pagar, pessoas, cartoes…), mais recente primeiro.</summary>
    [HttpGet("{tipo}/{id:guid}")]
    [ProducesResponseType(typeof(IReadOnlyList<AuditoriaEntradaResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<IReadOnlyList<AuditoriaEntradaResponse>>> Historico(
        string tipo, Guid id, CancellationToken cancellationToken) =>
        Ok(await service.ObterHistoricoAsync(tipo, id, cancellationToken));

    /// <summary>
    /// Histórico de uma entidade paginado (mais recente primeiro), com total de eventos. Mesmo
    /// conteúdo de <c>GET {tipo}/{id}</c>, que continua devolvendo a lista completa (até 500).
    /// </summary>
    [HttpGet("{tipo}/{id:guid}/paginado")]
    [ProducesResponseType(typeof(AuditoriaListResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<AuditoriaListResponse>> HistoricoPaginado(
        string tipo, Guid id, CancellationToken cancellationToken,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 10) =>
        Ok(await service.ObterHistoricoPaginadoAsync(tipo, id, page, pageSize, cancellationToken));
}
