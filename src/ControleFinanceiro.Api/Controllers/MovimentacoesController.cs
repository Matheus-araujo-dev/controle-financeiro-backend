using ControleFinanceiro.Application.Financeiro.Movimentacoes;
using ControleFinanceiro.Application.Financeiro.Transferencias;
using ControleFinanceiro.Contracts.Common;
using ControleFinanceiro.Contracts.Errors;
using ControleFinanceiro.Contracts.Financeiro.Movimentacoes;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ControleFinanceiro.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/v1/movimentacoes")]
public sealed class MovimentacoesController(
    MovimentacaoFinanceiraAppService service,
    TransferenciaAppService transferencias) : ApiControllerBase
{
    [HttpGet]
    [ProducesResponseType(typeof(MovimentacaoListResponse), StatusCodes.Status200OK)]
    public async Task<ActionResult<MovimentacaoListResponse>> Listar(
        [FromQuery] MovimentacaoListQueryRequest query,
        CancellationToken cancellationToken)
    {
        return Ok(await service.ListarAsync(query, cancellationToken));
    }

    [HttpGet("{id:guid}")]
    [ProducesResponseType(typeof(MovimentacaoDetalheResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<MovimentacaoDetalheResponse>> ObterPorId(Guid id, CancellationToken cancellationToken)
    {
        var response = await service.ObterPorIdAsync(id, cancellationToken);
        return response is null ? NotFoundResponse() : Ok(response);
    }

    /// <summary>
    /// Edita a transferência entre contas a que a movimentação pertence (aceita o ID da saída ou da entrada):
    /// data, valor, contas de origem/destino e observação, nas duas movimentações.
    /// </summary>
    [HttpPut("{id:guid}/transferencia")]
    [ProducesResponseType(typeof(MovimentacaoDetalheResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<MovimentacaoDetalheResponse>> EditarTransferencia(
        Guid id,
        [FromBody] EditarTransferenciaRequest request,
        CancellationToken cancellationToken)
    {
        if (await transferencias.EditarPorMovimentacaoAsync(id, request, cancellationToken) is null)
            return NotFoundResponse();

        var response = await service.ObterPorIdAsync(id, cancellationToken);
        return response is null ? NotFoundResponse() : Ok(response);
    }
}
