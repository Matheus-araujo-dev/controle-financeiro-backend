using ControleFinanceiro.Api.Configuration;
using ControleFinanceiro.Application.Financeiro.Recorrencias;
using ControleFinanceiro.Contracts.Financeiro.Common;
using ControleFinanceiro.SharedKernel.Abstractions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace ControleFinanceiro.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/v1/recorrencias")]
public sealed class RecorrenciasController(RecorrenciaAppService service, IClock clock) : ApiControllerBase
{
    [HttpGet]
    [ProducesResponseType(typeof(RecorrenciaListResponse), StatusCodes.Status200OK)]
    public async Task<ActionResult<RecorrenciaListResponse>> Listar(
        [FromQuery] RecorrenciaListQueryRequest query,
        CancellationToken cancellationToken)
    {
        return Ok(await service.ListarAsync(query, cancellationToken));
    }

    [HttpGet("{id:guid}")]
    [ProducesResponseType(typeof(RecorrenciaListItemResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<RecorrenciaListItemResponse>> Obter(Guid id, CancellationToken cancellationToken)
    {
        var response = await service.ObterAsync(id, cancellationToken);
        if (response is null) return NotFoundResponse("Recorrência não encontrada.");
        return Ok(response);
    }

    [HttpPost("{id:guid}/pausar")]
    [EnableRateLimiting(RateLimitPolicies.StandardPolicy)]
    [ProducesResponseType(typeof(RecorrenciaListItemResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<RecorrenciaListItemResponse>> Pausar(Guid id, CancellationToken cancellationToken)
    {
        var response = await service.PausarAsync(id, cancellationToken);
        return Ok(response);
    }

    [HttpPost("{id:guid}/retomar")]
    [EnableRateLimiting(RateLimitPolicies.StandardPolicy)]
    [ProducesResponseType(typeof(RecorrenciaListItemResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<RecorrenciaListItemResponse>> Retomar(Guid id, CancellationToken cancellationToken)
    {
        var response = await service.RetomarAsync(id, cancellationToken);
        return Ok(response);
    }

    [HttpPost("{id:guid}/encerrar")]
    [ProducesResponseType(typeof(RecorrenciaListItemResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<RecorrenciaListItemResponse>> Encerrar(Guid id, CancellationToken cancellationToken)
        => Ok(await service.EncerrarAsync(id, cancellationToken));

    [HttpPost("gerar-ocorrencias")]
    [EnableRateLimiting(RateLimitPolicies.StandardPolicy)]
    [ProducesResponseType(typeof(GerarOcorrenciasResultResponse), StatusCodes.Status200OK)]
    public async Task<ActionResult<GerarOcorrenciasResultResponse>> GerarOcorrencias(CancellationToken cancellationToken)
    {
        var resultado = await service.GerarOcorrenciasRecorrentesNoMesAsync(
            DataReferencia.Hoje(clock), cancellationToken);
        return Ok(resultado);
    }
}
