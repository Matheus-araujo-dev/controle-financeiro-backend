using ControleFinanceiro.Application.Conciliacao;
using ControleFinanceiro.Application.Financeiro.Importacao;
using ControleFinanceiro.Contracts.Conciliacao;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using ControleFinanceiro.Api.Configuration;

namespace ControleFinanceiro.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/v1/faturas/{faturaId:guid}/conciliacoes")]
public sealed class ConciliacoesFaturaController(ConciliacaoFaturaAppService service, CriarItemFaturaAppService criacao, ConciliacaoFaturaLoteAppService lote, RevisaoFaturaAppService revisao, ControleFinanceiro.SharedKernel.Abstractions.IClock clock) : ApiControllerBase
{
    [HttpGet("{id:guid}")]
    [ProducesResponseType(typeof(ConciliacaoFaturaResponse), StatusCodes.Status200OK)]
    public async Task<ActionResult<ConciliacaoFaturaResponse>> Obter(Guid faturaId, Guid id, CancellationToken ct)
    {
        var result = await service.ObterAsync(faturaId, id, ct);
        return result is null ? NotFoundResponse() : Ok(result);
    }

    [HttpPost("{id:guid}/itens/{itemId:guid}/vincular")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Vincular(Guid faturaId, Guid id, Guid itemId, VincularItemFaturaRequest request, CancellationToken ct)
        => await service.VincularAsync(faturaId, id, itemId, request, ct) ? NoContent() : NotFoundResponse();

    [HttpPost("{id:guid}/itens/{itemId:guid}/criar")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Criar(Guid faturaId, Guid id, Guid itemId, CriarItemFaturaRequest request, CancellationToken ct)
        => await criacao.CriarAsync(faturaId, id, itemId, request, ct) ? NoContent() : NotFoundResponse();

    /// <summary>Vincular, criar e ignorar vários itens numa chamada (até 100), com resultado por item.</summary>
    [HttpPost("{id:guid}/itens/lote")]
    [ProducesResponseType(typeof(ProcessarLoteFaturaResponse), StatusCodes.Status200OK)]
    public async Task<ActionResult<ProcessarLoteFaturaResponse>> Lote(Guid faturaId, Guid id, ProcessarLoteFaturaRequest request, CancellationToken ct)
    {
        var result = await lote.ProcessarAsync(faturaId, id, request, ct);
        return result is null ? NotFoundResponse() : Ok(result);
    }

    /// <summary>
    /// Confirma a revisão numa operação só (a mesma do MCP <c>processar_revisao_fatura</c>): sem limite de
    /// itens por chamada, exige o aceite da leitura parcial e, com <c>simular</c>, não grava nada.
    /// </summary>
    [HttpPost("{id:guid}/revisao")]
    [ProducesResponseType(typeof(ProcessarRevisaoFaturaResponse), StatusCodes.Status200OK)]
    public async Task<ActionResult<ProcessarRevisaoFaturaResponse>> ProcessarRevisao(Guid faturaId, Guid id, ProcessarRevisaoFaturaRequest request, CancellationToken ct)
    {
        var result = await revisao.ProcessarAsync(faturaId, id, request, ct);
        return result is null ? NotFoundResponse() : Ok(result);
    }

    /// <summary>Grava vários rascunhos numa chamada (até 100), com resultado por item.</summary>
    [HttpPut("{id:guid}/rascunhos")]
    [ProducesResponseType(typeof(SalvarRascunhosFaturaResponse), StatusCodes.Status200OK)]
    public async Task<ActionResult<SalvarRascunhosFaturaResponse>> Rascunhos(Guid faturaId, Guid id, SalvarRascunhosFaturaRequest request, CancellationToken ct)
    {
        var result = await service.SalvarRascunhosAsync(faturaId, id, request, ct);
        return result is null ? NotFoundResponse() : Ok(result);
    }

    /// <summary>Aceite explícito de uma leitura parcial (soma dos itens diferente do total do documento).</summary>
    [HttpPost("{id:guid}/aceitar-leitura-parcial")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> AceitarLeituraParcial(Guid faturaId, Guid id, CancellationToken ct)
        => await service.AceitarLeituraParcialAsync(faturaId, id, clock.UtcNow, ct) ? NoContent() : NotFoundResponse();

    [HttpGet]
    [ProducesResponseType(typeof(IReadOnlyList<RevisaoFaturaResumoResponse>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<RevisaoFaturaResumoResponse>>> Listar(Guid faturaId, CancellationToken ct)
        => Ok(await service.ListarAsync(faturaId, ct));

    [HttpPut("{id:guid}/itens/{itemId:guid}/rascunho")]
    [ProducesResponseType(typeof(RascunhoFaturaResponse), StatusCodes.Status200OK)]
    public async Task<ActionResult<RascunhoFaturaResponse>> Rascunho(Guid faturaId, Guid id, Guid itemId, RascunhoFaturaRequest request, CancellationToken ct)
    {
        var result = await service.SalvarRascunhoAsync(faturaId, id, itemId, request, ct);
        return result is null ? NotFoundResponse() : Ok(result);
    }

    [HttpPost("{id:guid}/itens/{itemId:guid}/previa-reembolso")]
    [ProducesResponseType(typeof(IReadOnlyList<PreviaReembolsoFaturaResponse>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<PreviaReembolsoFaturaResponse>>> PreviaReembolso(
        Guid faturaId, Guid id, Guid itemId, PreviaReembolsoFaturaRequest request, CancellationToken ct)
    {
        var result = await service.PreviaReembolsoAsync(faturaId, id, itemId, request, ct);
        return result is null ? NotFoundResponse() : Ok(result);
    }

    [HttpPost("{id:guid}/itens/{itemId:guid}/ignorar")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Ignorar(Guid faturaId, Guid id, Guid itemId, CancellationToken ct)
        => await service.IgnorarAsync(faturaId, id, itemId, ct) ? NoContent() : NotFoundResponse();

    [HttpPost("{id:guid}/sugerir")]
    [EnableRateLimiting(RateLimitPolicies.AiPolicy)]
    [ProducesResponseType(typeof(SugestoesConciliacaoResponse), StatusCodes.Status200OK)]
    public async Task<ActionResult<SugestoesConciliacaoResponse>> Sugerir(Guid faturaId, Guid id, CancellationToken ct)
    {
        var result = await service.SugerirAsync(faturaId, id, ct);
        return result is null ? NotFoundResponse() : Ok(result);
    }
}
