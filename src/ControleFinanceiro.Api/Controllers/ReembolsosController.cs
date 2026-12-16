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
    /// <summary>
    /// Backfill (idempotente): liga um reembolso avulso de uma ocorrência de despesa recorrente à recorrência
    /// e gera os reembolsos que faltam nas ocorrências seguintes (mesmo pagador, recebedor, forma, valor,
    /// rateio e padrão de vencimento). Rodar de novo não duplica.
    /// </summary>
    [HttpPost("{grupoReembolsoId:guid}/aplicar-recorrencia")]
    [ProducesResponseType(typeof(CriarReembolsoContaPagarResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<CriarReembolsoContaPagarResponse>> AplicarNaRecorrencia(
        Guid grupoReembolsoId,
        CancellationToken cancellationToken)
    {
        var response = await service.AplicarNaRecorrenciaAsync(grupoReembolsoId, cancellationToken);
        return response is null ? NotFoundResponse("Reembolso não encontrado.") : Ok(response);
    }

    /// <summary>
    /// Reembolso recorrente (item de receita da tela de recorrências): modelo, recorrência da despesa de
    /// origem, período e as contas a receber geradas. 404 quando o grupo não é (mais) recorrente.
    /// </summary>
    [HttpGet("{grupoReembolsoId:guid}/recorrencia")]
    [ProducesResponseType(typeof(ReembolsoRecorrenteDetalheResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ReembolsoRecorrenteDetalheResponse>> ObterRecorrente(
        Guid grupoReembolsoId,
        CancellationToken cancellationToken)
    {
        var response = await service.ObterRecorrenteAsync(grupoReembolsoId, cancellationToken);
        return response is null ? NotFoundResponse("Reembolso recorrente não encontrado.") : Ok(response);
    }

    /// <summary>Prévia da edição de um reembolso recorrente: quantos reembolsos mudam e em quais meses.</summary>
    [HttpPost("{grupoReembolsoId:guid}/recorrencia/previa")]
    [ProducesResponseType(typeof(PropagacaoReembolsoResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<PropagacaoReembolsoResponse>> PreverPropagacao(
        Guid grupoReembolsoId,
        [FromBody] PropagarReembolsoRecorrenteRequest request,
        CancellationToken cancellationToken) =>
        Ok(await service.PreverPropagacaoAsync(grupoReembolsoId, request, cancellationToken));

    /// <summary>Edita um reembolso recorrente: só esta ocorrência ou esta e as futuras em aberto (e o modelo).</summary>
    [HttpPost("{grupoReembolsoId:guid}/recorrencia/propagar")]
    [ProducesResponseType(typeof(PropagacaoReembolsoResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<PropagacaoReembolsoResponse>> Propagar(
        Guid grupoReembolsoId,
        [FromBody] PropagarReembolsoRecorrenteRequest request,
        CancellationToken cancellationToken) =>
        Ok(await service.PropagarAsync(grupoReembolsoId, request, cancellationToken));
}
