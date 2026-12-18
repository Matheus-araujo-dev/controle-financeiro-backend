using ControleFinanceiro.Application.Financeiro.Common;
using ControleFinanceiro.Application.Financeiro.ContasReceber;
using ControleFinanceiro.Contracts.Common;
using ControleFinanceiro.Contracts.Errors;
using ControleFinanceiro.Contracts.Financeiro.Common;
using ControleFinanceiro.Contracts.Financeiro.ContasReceber;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace ControleFinanceiro.Api.Controllers;

[ApiController]
[Authorize]
[EnableRateLimiting("Relaxed")]
[Route("api/v1/contas-receber")]
public sealed class ContasReceberController(ContaReceberAppService service) : ApiControllerBase
{
    [HttpGet]
    [ProducesResponseType(typeof(ContaReceberListResponse), StatusCodes.Status200OK)]
    public async Task<ActionResult<ContaReceberListResponse>> Listar(
        [FromQuery] ContaReceberListQueryRequest query,
        CancellationToken cancellationToken)
    {
        return Ok(await service.ListarAsync(query, cancellationToken));
    }

    [HttpGet("{id:guid}")]
    [ProducesResponseType(typeof(ContaReceberDetalheResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ContaReceberDetalheResponse>> ObterPorId(Guid id, CancellationToken cancellationToken)
    {
        var response = await service.ObterPorIdAsync(id, cancellationToken);
        return response is null ? NotFoundResponse() : Ok(response);
    }

    [HttpPost]
    [ProducesResponseType(typeof(ContaReceberDetalheResponse), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ControleFinanceiro.Contracts.Financeiro.Common.ContaDuplicadaErrorResponse), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<ContaReceberDetalheResponse>> Criar(
        [FromBody] CriarContaReceberRequest request,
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
    [ProducesResponseType(typeof(ContaReceberDetalheResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ContaReceberDetalheResponse>> AlterarCategoria(
        Guid id,
        [FromBody] AlterarCategoriaLancamentoRequest request,
        [FromServices] ReclassificacaoCategoriaService reclassificacao,
        CancellationToken cancellationToken)
    {
        var response = await reclassificacao.AlterarCategoriaContaReceberAsync(id, request, cancellationToken);
        return response is null ? NotFoundResponse() : Ok(response);
    }

    [HttpPut("{id:guid}")]
    [ProducesResponseType(typeof(ContaReceberDetalheResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ContaReceberDetalheResponse>> Atualizar(
        Guid id,
        [FromBody] AtualizarContaReceberRequest request,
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
        var response = await previa.PreverContaReceberAsync(id, escopo ?? "EstaEFuturas", cancellationToken);
        return response is null ? NotFoundResponse() : Ok(response);
    }

    [HttpPost("{id:guid}/alterar-futuras")]
    [ProducesResponseType(typeof(ContaReceberDetalheResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ContaReceberDetalheResponse>> AlterarFuturas(
        Guid id,
        [FromBody] AtualizarContaReceberRequest request,
        CancellationToken cancellationToken)
    {
        var response = await service.AlterarFuturasAsync(id, request, cancellationToken);
        return response is null ? NotFoundResponse() : Ok(response);
    }

    [HttpPost("{id:guid}/gerar-ocorrencias")]
    [ProducesResponseType(typeof(ContaReceberDetalheResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ContaReceberDetalheResponse>> GerarOcorrencias(
        Guid id,
        [FromBody] GerarOcorrenciasRecorrenciaRequest request,
        CancellationToken cancellationToken)
    {
        var response = await service.GerarOcorrenciasAsync(id, request, cancellationToken);
        return response is null ? NotFoundResponse() : Ok(response);
    }

    [HttpPost("{id:guid}/pausar-recorrencia")]
    [ProducesResponseType(typeof(ContaReceberDetalheResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ContaReceberDetalheResponse>> PausarRecorrencia(Guid id, CancellationToken cancellationToken)
    {
        var response = await service.PausarRecorrenciaAsync(id, cancellationToken);
        return response is null ? NotFoundResponse() : Ok(response);
    }

    [HttpPost("{id:guid}/encerrar-recorrencia")]
    [ProducesResponseType(typeof(ContaReceberDetalheResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ContaReceberDetalheResponse>> EncerrarRecorrencia(
        Guid id,
        [FromBody] EncerrarRecorrenciaRequest request,
        CancellationToken cancellationToken)
    {
        var response = await service.EncerrarRecorrenciaAsync(id, request, cancellationToken);
        return response is null ? NotFoundResponse() : Ok(response);
    }

    [HttpPost("{id:guid}/liquidar")]
    [ProducesResponseType(typeof(ContaReceberDetalheResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ContaReceberDetalheResponse>> Liquidar(
        Guid id,
        [FromBody] LiquidarContaReceberRequest request,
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
        Ok(await lote.LiquidarContasReceberAsync(request, cancellationToken));

    [HttpPost("{id:guid}/estornar")]
    [ProducesResponseType(typeof(ContaReceberDetalheResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ContaReceberDetalheResponse>> Estornar(Guid id, CancellationToken cancellationToken)
    {
        var response = await service.EstornarAsync(id, cancellationToken);
        return response is null ? NotFoundResponse() : Ok(response);
    }

    [HttpPost("{id:guid}/cancelar")]
    [ProducesResponseType(typeof(ContaReceberDetalheResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ContaReceberDetalheResponse>> Cancelar(Guid id, [FromBody] CancelarContaReceberRequest? request, CancellationToken cancellationToken)
    {
        var response = await service.CancelarAsync(id, request, cancellationToken);
        return response is null ? NotFoundResponse() : Ok(response);
    }

    [HttpGet("{id:guid}/historico")]
    [ProducesResponseType(typeof(IReadOnlyList<HistoricoEntradaResponse>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<HistoricoEntradaResponse>>> ObterHistorico(Guid id, CancellationToken cancellationToken)
    {
        return Ok(await service.ObterHistoricoAsync(id, cancellationToken));
    }
}
