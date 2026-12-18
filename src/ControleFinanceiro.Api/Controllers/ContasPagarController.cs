using ControleFinanceiro.Application.Financeiro.Common;
using ControleFinanceiro.Application.Financeiro.ContasPagar;
using ControleFinanceiro.Application.Financeiro.ContasPagar.Queries;
using ControleFinanceiro.Contracts.Common;
using ControleFinanceiro.Contracts.Errors;
using ControleFinanceiro.Contracts.Financeiro.Common;
using ControleFinanceiro.Contracts.Financeiro.ContasPagar;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace ControleFinanceiro.Api.Controllers;

[ApiController]
[Authorize]
[EnableRateLimiting("Relaxed")]
[Route("api/v1/contas-pagar")]
public sealed class ContasPagarController(ContaPagarAppService service, ISender mediator) : ApiControllerBase
{
    [HttpGet]
    [ProducesResponseType(typeof(ContaPagarListResponse), StatusCodes.Status200OK)]
    public async Task<ActionResult<ContaPagarListResponse>> Listar(
        [FromQuery] ContaPagarListQueryRequest query,
        CancellationToken cancellationToken)
    {
        return Ok(await mediator.Send(new ListarContasPagarQuery(query), cancellationToken));
    }

    [HttpGet("cursor")]
    [ProducesResponseType(typeof(CursorPagedResult<ContaPagarResumoResponse>), StatusCodes.Status200OK)]
    public async Task<ActionResult<CursorPagedResult<ContaPagarResumoResponse>>> ListarCursor(
        [FromQuery] ContaPagarCursorQueryRequest query,
        [FromServices] IContaPagarQueryService queryService,
        CancellationToken cancellationToken)
    {
        return Ok(await queryService.ListarCursorAsync(query, cancellationToken));
    }

    [HttpGet("{id:guid}")]
    [ProducesResponseType(typeof(ContaPagarDetalheResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ContaPagarDetalheResponse>> ObterPorId(Guid id, CancellationToken cancellationToken)
    {
        var response = await service.ObterPorIdAsync(id, cancellationToken);
        return response is null ? NotFoundResponse() : Ok(response);
    }

    [HttpPost]
    [ProducesResponseType(typeof(ContaPagarDetalheResponse), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ControleFinanceiro.Contracts.Financeiro.Common.ContaDuplicadaErrorResponse), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<ContaPagarDetalheResponse>> Criar(
        [FromBody] CriarContaPagarRequest request,
        [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey,
        CancellationToken cancellationToken)
    {
        var response = await service.CriarAsync(request, idempotencyKey, cancellationToken);
        return CreatedAtAction(nameof(ObterPorId), new { id = response.Id }, response);
    }

    /// <summary>
    /// Corrige só a categoria (rateio). Aceita conta liquidada, item de fatura fechada/paga e mês
    /// fechado: a categoria é classificação e não muda valor, saldo, status nem vencimento.
    /// </summary>
    [HttpPut("{id:guid}/categoria")]
    [ProducesResponseType(typeof(ContaPagarDetalheResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ContaPagarDetalheResponse>> AlterarCategoria(
        Guid id,
        [FromBody] AlterarCategoriaLancamentoRequest request,
        [FromServices] ReclassificacaoCategoriaService reclassificacao,
        CancellationToken cancellationToken)
    {
        var response = await reclassificacao.AlterarCategoriaContaPagarAsync(id, request, cancellationToken);
        return response is null ? NotFoundResponse() : Ok(response);
    }

    [HttpPut("{id:guid}")]
    [ProducesResponseType(typeof(ContaPagarDetalheResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ContaPagarDetalheResponse>> Atualizar(
        Guid id,
        [FromBody] AtualizarContaPagarRequest request,
        CancellationToken cancellationToken)
    {
        var response = await service.AtualizarAsync(id, request, cancellationToken);
        return response is null ? NotFoundResponse() : Ok(response);
    }

    /// <summary>
    /// Prévia do alcance da edição de uma ocorrência de recorrência: escopo "SoEsta" ou "EstaEFuturas" (esta e as
    /// futuras em aberto e o modelo da recorrência). Mesmo resumo que o MCP mostra no alterar_lancamento.
    /// </summary>
    [HttpGet("{id:guid}/alterar-futuras/previa")]
    [ProducesResponseType(typeof(PreviaAlteracaoRecorrenciaResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<PreviaAlteracaoRecorrenciaResponse>> PreviaAlterarFuturas(
        Guid id,
        [FromQuery] string? escopo,
        [FromServices] ControleFinanceiro.Application.Financeiro.Recorrencias.PreviaAlteracaoRecorrenciaService previa,
        CancellationToken cancellationToken)
    {
        var response = await previa.PreverContaPagarAsync(id, escopo ?? "EstaEFuturas", cancellationToken);
        return response is null ? NotFoundResponse() : Ok(response);
    }

    [HttpPost("{id:guid}/alterar-futuras")]
    [ProducesResponseType(typeof(ContaPagarDetalheResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ContaPagarDetalheResponse>> AlterarFuturas(
        Guid id,
        [FromBody] AtualizarContaPagarRequest request,
        CancellationToken cancellationToken)
    {
        var response = await service.AlterarFuturasAsync(id, request, cancellationToken);
        return response is null ? NotFoundResponse() : Ok(response);
    }

    [HttpPost("{id:guid}/gerar-ocorrencias")]
    [ProducesResponseType(typeof(ContaPagarDetalheResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ContaPagarDetalheResponse>> GerarOcorrencias(
        Guid id,
        [FromBody] GerarOcorrenciasRecorrenciaRequest request,
        CancellationToken cancellationToken)
    {
        var response = await service.GerarOcorrenciasAsync(id, request, cancellationToken);
        return response is null ? NotFoundResponse() : Ok(response);
    }

    [HttpPost("{id:guid}/pausar-recorrencia")]
    [ProducesResponseType(typeof(ContaPagarDetalheResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ContaPagarDetalheResponse>> PausarRecorrencia(Guid id, CancellationToken cancellationToken)
    {
        var response = await service.PausarRecorrenciaAsync(id, cancellationToken);
        return response is null ? NotFoundResponse() : Ok(response);
    }

    [HttpPost("{id:guid}/encerrar-recorrencia")]
    [ProducesResponseType(typeof(ContaPagarDetalheResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ContaPagarDetalheResponse>> EncerrarRecorrencia(
        Guid id,
        [FromBody] EncerrarRecorrenciaRequest request,
        CancellationToken cancellationToken)
    {
        var response = await service.EncerrarRecorrenciaAsync(id, request, cancellationToken);
        return response is null ? NotFoundResponse() : Ok(response);
    }

    [HttpPost("{id:guid}/liquidar")]
    [ProducesResponseType(typeof(ContaPagarDetalheResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ContaPagarDetalheResponse>> Liquidar(
        Guid id,
        [FromBody] LiquidarContaPagarRequest request,
        CancellationToken cancellationToken)
    {
        var response = await service.LiquidarAsync(id, request, cancellationToken);
        return response is null ? NotFoundResponse() : Ok(response);
    }

    /// <summary>
    /// Liquida várias contas pelo saldo em aberto, uma transação por conta (máximo de 100). A
    /// resposta é sempre 200 com o resultado de cada conta; uma falha não desfaz as demais.
    /// </summary>
    [HttpPost("liquidar-lote")]
    [ProducesResponseType(typeof(LiquidacaoLoteResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<LiquidacaoLoteResponse>> LiquidarLote(
        [FromBody] LiquidarContasLoteRequest request,
        [FromServices] Application.Financeiro.Common.LiquidacaoEmLoteAppService lote,
        CancellationToken cancellationToken) =>
        Ok(await lote.LiquidarContasPagarAsync(request, cancellationToken));

    [HttpPost("{id:guid}/estornar")]
    [ProducesResponseType(typeof(ContaPagarDetalheResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ContaPagarDetalheResponse>> Estornar(Guid id, CancellationToken cancellationToken)
    {
        var response = await service.EstornarAsync(id, cancellationToken);
        return response is null ? NotFoundResponse() : Ok(response);
    }

    [HttpPost("{id:guid}/cancelar")]
    [ProducesResponseType(typeof(ContaPagarDetalheResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ContaPagarDetalheResponse>> Cancelar(
        Guid id,
        [FromBody] CancelarContaPagarRequest? request,
        CancellationToken cancellationToken)
    {
        var response = await service.CancelarAsync(id, request, cancellationToken);
        return response is null ? NotFoundResponse() : Ok(response);
    }

    // CC-10: o frontend usa POST; o DELETE fica só como alias de compatibilidade.
    [HttpPost("{id:guid}/remover-da-fatura")]
    [HttpDelete("{id:guid}/remover-da-fatura")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> RemoverDaFatura(Guid id, CancellationToken cancellationToken)
    {
        var found = await service.RemoverDaFaturaAsync(id, cancellationToken);
        return found ? NoContent() : NotFoundResponse();
    }

    [HttpGet("{id:guid}/historico")]
    [ProducesResponseType(typeof(IReadOnlyList<HistoricoEntradaResponse>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<HistoricoEntradaResponse>>> ObterHistorico(Guid id, CancellationToken cancellationToken)
    {
        return Ok(await service.ObterHistoricoAsync(id, cancellationToken));
    }
}
