using ControleFinanceiro.Api.Filters;
using ControleFinanceiro.Application.Financeiro.Faturas;
using ControleFinanceiro.Contracts.Common;
using ControleFinanceiro.Contracts.Errors;
using ControleFinanceiro.Contracts.Financeiro.Faturas;
using ControleFinanceiro.SharedKernel.Abstractions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ControleFinanceiro.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/v1/faturas")]
public sealed class FaturasController(
    FaturaCartaoAppService service) : ApiControllerBase
{
    [HttpGet]
    [ProducesResponseType(typeof(FaturaListResponse), StatusCodes.Status200OK)]
    public async Task<ActionResult<FaturaListResponse>> Listar(
        [FromQuery] FaturaListQueryRequest query,
        CancellationToken cancellationToken)
    {
        return Ok(await service.ListarAsync(query, cancellationToken));
    }

    [HttpGet("{id:guid}")]
    [ProducesResponseType(typeof(FaturaDetalheResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<FaturaDetalheResponse>> ObterPorId(Guid id, CancellationToken cancellationToken)
    {
        var response = await service.ObterPorIdAsync(id, cancellationToken);
        return response is null ? NotFoundResponse() : Ok(response);
    }

    [HttpGet("{id:guid}/itens")]
    [ProducesResponseType(typeof(FaturaItensResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<FaturaItensResponse>> ListarItens(
        Guid id,
        [FromQuery] FaturaItensQueryRequest query,
        CancellationToken cancellationToken)
    {
        var response = await service.ListarItensPaginadoAsync(id, query, cancellationToken);
        return response is null ? NotFoundResponse() : Ok(response);
    }

    [HttpPost("{id:guid}/pagar")]
    [ApenasAdministrador]
    [ProducesResponseType(typeof(FaturaDetalheResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<FaturaDetalheResponse>> Pagar(
        Guid id,
        [FromBody] PagarFaturaRequest request,
        CancellationToken cancellationToken)
    {
        var response = await service.PagarAsync(id, request, cancellationToken);
        return response is null ? NotFoundResponse() : Ok(response);
    }

    [HttpPost("{id:guid}/fechar")]
    [ApenasAdministrador]
    [ProducesResponseType(typeof(FaturaDetalheResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<FaturaDetalheResponse>> Fechar(
        Guid id,
        [FromBody(EmptyBodyBehavior = Microsoft.AspNetCore.Mvc.ModelBinding.EmptyBodyBehavior.Allow)] FecharFaturaRequest? request,
        CancellationToken cancellationToken)
    {
        var response = await service.FecharAsync(id, request?.CodigoPagamento, cancellationToken);
        return response is null ? NotFoundResponse() : Ok(response);
    }

    /// <summary>
    /// Grava, troca ou remove (código nulo ou vazio) o código de pagamento da fatura fechada ou paga:
    /// linha digitável, código de barras ou Pix copia e cola. Não altera valor nem status.
    /// Permitido a administrador e membro (decisão do dono); pagar, fechar, estornar e reabrir são só
    /// de administrador. Visualizador é barrado pelo PapelEscritaFilter. Remover código inexistente
    /// é idempotente (200, sem mudança).
    /// </summary>
    [HttpPut("{id:guid}/codigo-pagamento")]
    [ProducesResponseType(typeof(FaturaDetalheResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<FaturaDetalheResponse>> DefinirCodigoPagamento(
        Guid id,
        [FromBody] DefinirCodigoPagamentoFaturaRequest request,
        CancellationToken cancellationToken)
    {
        var response = await service.DefinirCodigoPagamentoAsync(id, request.CodigoPagamento, cancellationToken);
        return response is null ? NotFoundResponse() : Ok(response);
    }

    [HttpPost("{id:guid}/estornar")]
    [ApenasAdministrador]
    [ProducesResponseType(typeof(FaturaDetalheResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<FaturaDetalheResponse>> Estornar(Guid id, CancellationToken cancellationToken)
    {
        var response = await service.EstornarAsync(id, cancellationToken);
        return response is null ? NotFoundResponse() : Ok(response);
    }

    [HttpPost("{id:guid}/reabrir")]
    [ApenasAdministrador]
    [ProducesResponseType(typeof(FaturaDetalheResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<FaturaDetalheResponse>> Reabrir(Guid id, CancellationToken cancellationToken)
    {
        var response = await service.ReabrirAsync(id, cancellationToken);
        return response is null ? NotFoundResponse() : Ok(response);
    }
}
