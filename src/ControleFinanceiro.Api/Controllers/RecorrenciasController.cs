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
public sealed class RecorrenciasController(
    RecorrenciaAppService service,
    ConfiguracaoRecorrenciaAppService configuracaoService,
    IClock clock) : ApiControllerBase
{
    /// <summary>
    /// Horizonte de geração das recorrências da família: meses à frente (padrão 6) ou "gerar todas"
    /// (até a data fim de cada regra, com teto de <c>mesesTetoGerarTodas</c> meses a partir de hoje —
    /// regra sem data fim fica nesse teto). Qualquer membro pode ler.
    /// </summary>
    [HttpGet("configuracao")]
    [ProducesResponseType(typeof(ConfiguracaoRecorrenciaResponse), StatusCodes.Status200OK)]
    public async Task<ActionResult<ConfiguracaoRecorrenciaResponse>> ObterConfiguracao(CancellationToken cancellationToken) =>
        Ok(await configuracaoService.ObterAsync(cancellationToken));

    /// <summary>
    /// Altera o horizonte (só administrador da família). Aumentar gera na hora as ocorrências que
    /// faltam (<c>ocorrenciasGeradas</c>); diminuir não apaga nem cancela contas já geradas.
    /// </summary>
    [HttpPut("configuracao")]
    [EnableRateLimiting(RateLimitPolicies.StandardPolicy)]
    [ProducesResponseType(typeof(ConfiguracaoRecorrenciaResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ControleFinanceiro.Contracts.Errors.ApiErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ControleFinanceiro.Contracts.Errors.ApiErrorResponse), StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<ConfiguracaoRecorrenciaResponse>> AtualizarConfiguracao(
        [FromBody] AtualizarConfiguracaoRecorrenciaRequest request,
        CancellationToken cancellationToken) =>
        Ok(await configuracaoService.AtualizarAsync(request, cancellationToken));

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

    /// <summary>
    /// Códigos de pagamento por competência (aaaa-mm) da recorrência de conta a pagar, com a
    /// ocorrência já gerada de cada mês.
    /// </summary>
    [HttpGet("{id:guid}/codigos-pagamento")]
    [ProducesResponseType(typeof(CodigosPagamentoRecorrenciaResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ControleFinanceiro.Contracts.Errors.ApiErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<CodigosPagamentoRecorrenciaResponse>> ObterCodigosPagamento(Guid id, CancellationToken cancellationToken) =>
        Ok(await service.ObterCodigosPagamentoAsync(id, cancellationToken));

    /// <summary>
    /// Define os códigos das competências enviadas (código vazio remove). A ocorrência em aberto
    /// já gerada do mês recebe o código; as geradas depois nascem com ele.
    /// </summary>
    [HttpPut("{id:guid}/codigos-pagamento")]
    [EnableRateLimiting(RateLimitPolicies.StandardPolicy)]
    [ProducesResponseType(typeof(CodigosPagamentoRecorrenciaResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ControleFinanceiro.Contracts.Errors.ApiErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<CodigosPagamentoRecorrenciaResponse>> DefinirCodigosPagamento(
        Guid id,
        [FromBody] DefinirCodigosPagamentoRecorrenciaRequest request,
        CancellationToken cancellationToken) =>
        Ok(await service.DefinirCodigosPagamentoAsync(id, request, cancellationToken));
}
