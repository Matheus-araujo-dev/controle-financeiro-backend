using ControleFinanceiro.Application.Conciliacao;
using ControleFinanceiro.Contracts.Common;
using ControleFinanceiro.Contracts.Conciliacao;
using ControleFinanceiro.Contracts.Errors;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using ControleFinanceiro.Api.Configuration;

namespace ControleFinanceiro.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/v1/conciliacoes")]
public sealed class ConciliacoesController(ConciliacaoAppService service, LancamentoItemExtratoAppService lancamentos) : ApiControllerBase
{
    [HttpPost]
    [EnableRateLimiting(RateLimitPolicies.UploadPolicy)]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(6 * 1024 * 1024)]
    [ProducesResponseType(typeof(ConciliacaoDetalheResponse), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<ConciliacaoDetalheResponse>> Iniciar(
        [FromForm] Guid contaBancariaId,
        IFormFile arquivo,
        CancellationToken cancellationToken)
    {
        await using var stream = arquivo.OpenReadStream();
        var response = await service.IniciarAsync(contaBancariaId, arquivo.FileName, stream, cancellationToken);
        return response is null ? NotFoundResponse() : Created(string.Empty, response);
    }

    [HttpGet]
    [ProducesResponseType(typeof(IReadOnlyCollection<ConciliacaoResumoResponse>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyCollection<ConciliacaoResumoResponse>>> Listar(CancellationToken cancellationToken)
    {
        return Ok(await service.ListarAsync(cancellationToken));
    }

    /// <summary>Listagem paginada no servidor, com busca pelo nome do arquivo e o nome da conta bancária.</summary>
    [HttpGet("paginado")]
    [ProducesResponseType(typeof(PagedResult<ConciliacaoResumoResponse>), StatusCodes.Status200OK)]
    public async Task<ActionResult<PagedResult<ConciliacaoResumoResponse>>> ListarPaginado(
        [FromQuery] ConciliacaoListQueryRequest query, CancellationToken cancellationToken)
    {
        return Ok(await service.ListarPaginadoAsync(query, cancellationToken));
    }

    [HttpGet("{id:guid}")]
    [ProducesResponseType(typeof(ConciliacaoDetalheResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ConciliacaoDetalheResponse>> Obter(Guid id, CancellationToken cancellationToken)
    {
        var response = await service.ObterAsync(id, cancellationToken);
        return response is null ? NotFoundResponse() : Ok(response);
    }

    // CC-10: ações como POST, igual à conciliação de fatura; o PATCH fica como alias de compatibilidade.
    [HttpPost("{conciliacaoId:guid}/itens/{itemId:guid}/conciliar")]
    [HttpPatch("{conciliacaoId:guid}/itens/{itemId:guid}/conciliar")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> ConciliarItem(
        Guid conciliacaoId, Guid itemId,
        [FromBody] ConciliarItemRequest request,
        CancellationToken cancellationToken)
    {
        return await service.ConciliarItemAsync(conciliacaoId, itemId, request, cancellationToken)
            ? NoContent() : NotFoundResponse();
    }

    /// <summary>
    /// UX-W-22: cria o lançamento de um item sem par (débito vira conta a pagar e crédito conta a
    /// receber, liquidadas na conta do extrato) e concilia o item, numa transação.
    /// </summary>
    [HttpPost("{conciliacaoId:guid}/itens/{itemId:guid}/criar-lancamento")]
    [ProducesResponseType(typeof(LancamentoItemExtratoResponse), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<LancamentoItemExtratoResponse>> CriarLancamento(
        Guid conciliacaoId, Guid itemId,
        [FromBody] CriarLancamentoItemExtratoRequest request,
        CancellationToken cancellationToken)
    {
        var response = await lancamentos.CriarAsync(conciliacaoId, itemId, request, cancellationToken);
        return response is null ? NotFoundResponse() : StatusCode(StatusCodes.Status201Created, response);
    }

    [HttpPost("{conciliacaoId:guid}/itens/{itemId:guid}/ignorar")]
    [HttpPatch("{conciliacaoId:guid}/itens/{itemId:guid}/ignorar")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> IgnorarItem(
        Guid conciliacaoId, Guid itemId,
        CancellationToken cancellationToken)
    {
        return await service.IgnorarItemAsync(conciliacaoId, itemId, cancellationToken)
            ? NoContent() : NotFoundResponse();
    }

    /// <summary>Movimentações que podem ser vinculadas ao item (mesma conta e sentido, até 3 dias da data do item, livres).</summary>
    [HttpGet("{conciliacaoId:guid}/itens/{itemId:guid}/candidatos")]
    [ProducesResponseType(typeof(IReadOnlyList<MovimentacaoConciliacaoResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<IReadOnlyList<MovimentacaoConciliacaoResponse>>> Candidatos(
        Guid conciliacaoId, Guid itemId,
        CancellationToken cancellationToken)
    {
        var candidatos = await service.ListarCandidatosAsync(conciliacaoId, itemId, cancellationToken);
        return candidatos is null ? NotFoundResponse() : Ok(candidatos);
    }

    /// <summary>Desfaz a conciliação (ou o "ignorar") do item: volta a pendente e solta a movimentação vinculada.</summary>
    [HttpPost("{conciliacaoId:guid}/itens/{itemId:guid}/desfazer")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> DesfazerItem(
        Guid conciliacaoId, Guid itemId,
        CancellationToken cancellationToken)
    {
        return await service.DesfazerItemAsync(conciliacaoId, itemId, cancellationToken)
            ? NoContent() : NotFoundResponse();
    }
}
