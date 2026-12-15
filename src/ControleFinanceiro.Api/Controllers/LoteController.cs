using ControleFinanceiro.Application.Common.Lixeira;
using ControleFinanceiro.Application.Common.Lote;
using ControleFinanceiro.Contracts.Errors;
using ControleFinanceiro.Contracts.Lote;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace ControleFinanceiro.Api.Controllers;

/// <summary>
/// Operações em lote (<c>POST /api/v1/{recurso}/lote</c>, até 500 itens, uma requisição só para o
/// rate limit) e exclusão individual para a lixeira dos recursos que antes não tinham exclusão.
/// <c>?simular=true</c> devolve a prévia sem gravar.
/// </summary>
[ApiController]
[Authorize]
[EnableRateLimiting("Relaxed")]
public sealed class LoteController(LoteAppService lote, ExclusaoLancamentoService exclusoes) : ApiControllerBase
{
    [HttpPost("api/v1/pessoas/lote")]
    [ProducesResponseType(typeof(LoteResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status400BadRequest)]
    public Task<LoteResponse> Pessoas([FromBody] LoteRequest request, [FromQuery] bool simular, CancellationToken ct) =>
        lote.ExecutarAsync(RecursosLote.Pessoas, request, simular, ct);

    [HttpPost("api/v1/contas-gerenciais/lote")]
    [ProducesResponseType(typeof(LoteResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status400BadRequest)]
    public Task<LoteResponse> ContasGerenciais([FromBody] LoteRequest request, [FromQuery] bool simular, CancellationToken ct) =>
        lote.ExecutarAsync(RecursosLote.ContasGerenciais, request, simular, ct);

    [HttpPost("api/v1/recorrencias/lote")]
    [ProducesResponseType(typeof(LoteResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status400BadRequest)]
    public Task<LoteResponse> Recorrencias([FromBody] LoteRequest request, [FromQuery] bool simular, CancellationToken ct) =>
        lote.ExecutarAsync(RecursosLote.Recorrencias, request, simular, ct);

    /// <summary>Contas a pagar e itens de fatura (compras de cartão são contas a pagar).</summary>
    [HttpPost("api/v1/contas-pagar/lote")]
    [ProducesResponseType(typeof(LoteResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status400BadRequest)]
    public Task<LoteResponse> ContasPagar([FromBody] LoteRequest request, [FromQuery] bool simular, CancellationToken ct) =>
        lote.ExecutarAsync(RecursosLote.ContasPagar, request, simular, ct);

    [HttpPost("api/v1/contas-receber/lote")]
    [ProducesResponseType(typeof(LoteResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status400BadRequest)]
    public Task<LoteResponse> ContasReceber([FromBody] LoteRequest request, [FromQuery] bool simular, CancellationToken ct) =>
        lote.ExecutarAsync(RecursosLote.ContasReceber, request, simular, ct);

    [HttpDelete("api/v1/contas-pagar/{id:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> ExcluirContaPagar(Guid id, CancellationToken ct) =>
        await exclusoes.ExcluirContaPagarAsync(id, ct) ? NoContent() : NotFoundResponse();

    [HttpDelete("api/v1/contas-receber/{id:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> ExcluirContaReceber(Guid id, CancellationToken ct) =>
        await exclusoes.ExcluirContaReceberAsync(id, ct) ? NoContent() : NotFoundResponse();

    [HttpDelete("api/v1/contas-gerenciais/{id:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> ExcluirCategoria(Guid id, CancellationToken ct) =>
        await exclusoes.ExcluirCategoriaAsync(id, ct) ? NoContent() : NotFoundResponse();

    [HttpDelete("api/v1/recorrencias/{id:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> ExcluirRecorrencia(Guid id, CancellationToken ct) =>
        await exclusoes.ExcluirRecorrenciaAsync(id, ct) is null ? NotFoundResponse() : NoContent();
}
