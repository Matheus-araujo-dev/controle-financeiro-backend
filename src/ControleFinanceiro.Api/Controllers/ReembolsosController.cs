using ControleFinanceiro.Application.Financeiro.Reembolsos;
using ControleFinanceiro.Contracts.Errors;
using ControleFinanceiro.Contracts.Financeiro.Reembolsos;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace ControleFinanceiro.Api.Controllers;

[ApiController]
[Authorize]
[EnableRateLimiting("Relaxed")]
[Route("api/v1/reembolsos")]
public sealed class ReembolsosController(IReembolsoAppService service) : ApiControllerBase
{
    [HttpPost("contas-pagar")]
    [ProducesResponseType(typeof(CriarReembolsoContaPagarResponse), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<CriarReembolsoContaPagarResponse>> CriarReembolsoContaPagar(
        [FromBody] CriarReembolsoContaPagarRequest request,
        CancellationToken cancellationToken)
    {
        var response = await service.CriarReembolsoContaPagarAsync(request, cancellationToken);
        return StatusCode(StatusCodes.Status201Created, response);
    }

    /// <summary>Sentido inverso: gera contas a pagar (reembolso/repasse) a partir de uma conta a receber existente.</summary>
    [HttpPost("contas-receber")]
    [ProducesResponseType(typeof(CriarReembolsoContaReceberResponse), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<CriarReembolsoContaReceberResponse>> CriarReembolsoContaReceber(
        [FromBody] CriarReembolsoContaReceberRequest request,
        CancellationToken cancellationToken)
    {
        var response = await service.CriarReembolsoContaReceberAsync(request, cancellationToken);
        return StatusCode(StatusCodes.Status201Created, response);
    }

    /// <summary>
    /// Cancela o reembolso (PRD-02): cancela as contas geradas do grupo e desvincula a conta de origem,
    /// que podem receber um novo reembolso. Recusa (400) se algum recebimento já foi registrado.
    /// </summary>
    [HttpPost("{grupoReembolsoId:guid}/cancelar")]
    [ProducesResponseType(typeof(CancelarReembolsoResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<CancelarReembolsoResponse>> CancelarReembolso(
        Guid grupoReembolsoId,
        CancellationToken cancellationToken)
    {
        var response = await service.CancelarReembolsoAsync(grupoReembolsoId, cancellationToken);
        return response is null ? NotFoundResponse("Reembolso não encontrado.") : Ok(response);
    }
}
