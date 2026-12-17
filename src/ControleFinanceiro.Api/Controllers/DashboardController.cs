using ControleFinanceiro.Application.Dashboard;
using ControleFinanceiro.Application.Dashboard.Queries;
using ControleFinanceiro.Api.Configuration;
using ControleFinanceiro.Contracts.Dashboard;
using ControleFinanceiro.Contracts.Errors;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ControleFinanceiro.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/v1/dashboard")]
public sealed class DashboardController(DashboardAppService service, ISender mediator) : ApiControllerBase
{
    [HttpGet("anomalias")]
    [ProducesResponseType(typeof(DashboardAnomaliasResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<DashboardAnomaliasResponse>> ObterAnomalias(
        [FromQuery] string mesReferencia, [FromServices] DashboardAnomaliasService anomalias,
        CancellationToken cancellationToken)
    {
        var err = ValidateMesReferencia(mesReferencia);
        if (err is not null) return err;
        return Ok(await anomalias.ObterAsync(mesReferencia, cancellationToken));
    }

    [HttpGet("resumo")]
    [ProducesResponseType(typeof(DashboardResumoResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<DashboardResumoResponse>> ObterResumo(
        [FromQuery] DashboardResumoQueryRequest query,
        CancellationToken cancellationToken)
    {
        var err = ValidateMesReferencia(query.MesReferencia);
        if (err is not null) return err;
        return Ok(await mediator.Send(new GetDashboardResumoQuery(query), cancellationToken));
    }

    [HttpGet("fluxo-caixa")]
    [ProducesResponseType(typeof(DashboardFluxoCaixaResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<DashboardFluxoCaixaResponse>> ObterFluxoCaixa(
        [FromQuery] DashboardFluxoCaixaQueryRequest query,
        CancellationToken cancellationToken)
    {
        var err = ValidateMesReferencia(query.MesReferencia);
        if (err is not null) return err;
        return Ok(await service.ObterFluxoCaixaAsync(query, cancellationToken));
    }

    [HttpGet("contas-gerenciais/resumo")]
    [ProducesResponseType(typeof(DashboardContaGerencialResumoResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<DashboardContaGerencialResumoResponse>> ObterResumoContasGerenciais(
        [FromQuery] DashboardContaGerencialResumoQueryRequest query,
        CancellationToken cancellationToken)
    {
        var err = ValidateMesReferencia(query.MesReferencia);
        if (err is not null) return err;
        return Ok(await service.ObterContasGerenciaisResumoAsync(query, cancellationToken));
    }

    [HttpGet("contas-gerenciais/serie")]
    [ProducesResponseType(typeof(DashboardContaGerencialSerieResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<DashboardContaGerencialSerieResponse>> ObterSerieContasGerenciais(
        [FromQuery] DashboardContaGerencialSerieQueryRequest query,
        CancellationToken cancellationToken)
    {
        var err = ValidateMesReferencia(query.MesReferencia);
        if (err is not null) return err;
        return Ok(await service.ObterContasGerenciaisSerieAsync(query, cancellationToken));
    }

    [HttpGet("contas-gerenciais/lancamentos")]
    [ProducesResponseType(typeof(DashboardContaGerencialLancamentosResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<DashboardContaGerencialLancamentosResponse>> ObterLancamentosContaGerencial(
        [FromQuery] DashboardContaGerencialLancamentosQueryRequest query,
        CancellationToken cancellationToken)
    {
        var err = ValidateMesReferencia(query.MesReferencia);
        if (err is not null) return err;
        return Ok(await service.ObterContaGerencialLancamentosAsync(query, cancellationToken));
    }

    [HttpGet("responsaveis/resumo")]
    [ProducesResponseType(typeof(DashboardResponsavelResumoResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<DashboardResponsavelResumoResponse>> ObterResumoPorResponsavel(
        [FromQuery] DashboardResponsavelQueryRequest query,
        CancellationToken cancellationToken)
    {
        var err = ValidateMesReferencia(query.MesReferencia);
        if (err is not null) return err;
        return Ok(await service.ObterResumoPorResponsavelAsync(query, cancellationToken));
    }

    [HttpGet("central-previsao/resumo")]
    [ProducesResponseType(typeof(DashboardCentralPrevisaoResumoResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<DashboardCentralPrevisaoResumoResponse>> ObterResumoCentralPrevisao(
        [FromQuery] DashboardCentralPrevisaoQueryRequest query,
        CancellationToken cancellationToken)
    {
        var err = ValidateMesReferencia(query.MesReferencia) ?? ValidateFiltrosPrevisao(query.Origem, query.Status);
        if (err is not null) return err;
        return Ok(await service.ObterCentralPrevisaoResumoAsync(query, cancellationToken));
    }

    [HttpGet("central-previsao/itens")]
    [ProducesResponseType(typeof(DashboardCentralPrevisaoItensResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<DashboardCentralPrevisaoItensResponse>> ObterItensCentralPrevisao(
        [FromQuery] DashboardCentralPrevisaoItensQueryRequest query,
        CancellationToken cancellationToken)
    {
        var err = ValidateMesReferencia(query.MesReferencia) ?? ValidateFiltrosPrevisao(query.Origem, query.Status);
        if (err is not null) return err;
        return Ok(await service.ObterCentralPrevisaoItensAsync(query, cancellationToken));
    }

    [HttpGet("comparativo-mensal")]
    [ProducesResponseType(typeof(DashboardComparativoMensalResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<DashboardComparativoMensalResponse>> ObterComparativoMensal(
        [FromQuery] DashboardComparativoMensalQueryRequest query,
        CancellationToken cancellationToken)
    {
        var err = ValidateMesReferencia(query.MesReferencia);
        if (err is not null) return err;
        return Ok(await service.ObterComparativoMensalAsync(query, cancellationToken));
    }

    /// <summary>
    /// Resultado do mês (receitas, despesas e saldo) pela regra única: vencimento, sem canceladas, item de
    /// cartão uma vez e conta da fatura fora, transferência fora. Alimenta o widget Receitas vs Despesas.
    /// </summary>
    [HttpGet("resultado-mes")]
    [ProducesResponseType(typeof(DashboardResultadoMesResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<DashboardResultadoMesResponse>> ObterResultadoMes(
        [FromQuery] DashboardResultadoMesQueryRequest query,
        CancellationToken cancellationToken)
    {
        var err = ValidateMesReferencia(query.Competencia);
        if (err is not null) return err;
        if (!DateOnly.TryParseExact(query.Competencia, "yyyy-MM", out var mes))
            return BadRequestResponse("Informe a competência no formato yyyy-MM.", "competencia");
        return Ok(await service.ObterResultadoMesAsync(mes.Year, mes.Month, cancellationToken));
    }

    /// <summary>
    /// Lançamentos que compõem receitas ou despesas do mês no widget Receitas vs Despesas, pela regra única
    /// do resultado do mês. A soma dos itens é igual ao total exibido.
    /// </summary>
    [HttpGet("resultado-mes/composicao")]
    [ProducesResponseType(typeof(DashboardResultadoMesComposicaoResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<DashboardResultadoMesComposicaoResponse>> ObterResultadoMesComposicao(
        [FromQuery] DashboardResultadoMesComposicaoQueryRequest query,
        CancellationToken cancellationToken)
    {
        var err = ValidateMesReferencia(query.Competencia);
        if (err is not null) return err;
        if (!DateOnly.TryParseExact(query.Competencia, "yyyy-MM", out var mes))
            return BadRequestResponse("Informe a competência no formato yyyy-MM.", "competencia");
        if (query.Tipo is not ("receitas" or "despesas"))
            return BadRequestResponse("Tipo deve ser 'receitas' ou 'despesas'.", "tipo");
        return Ok(await service.ObterResultadoMesComposicaoAsync(mes.Year, mes.Month, query.Tipo, cancellationToken));
    }

    private BadRequestObjectResult? ValidateFiltrosPrevisao(
        IReadOnlyCollection<DashboardCentralPrevisaoOrigem>? origem, IReadOnlyCollection<DashboardCentralPrevisaoStatus>? status)
    {
        try
        {
            CentralPrevisaoFiltros.Normalizar(origem, status);
            return null;
        }
        catch (ArgumentException ex)
        {
            return BadRequestResponse(ex.Message.Split(" (Parameter")[0], ex.ParamName ?? "origem");
        }
    }

    private BadRequestObjectResult? ValidateMesReferencia(string? mesReferencia)
    {
        if (mesReferencia is null) return null;
        if (!DateOnly.TryParseExact(mesReferencia, "yyyy-MM", out var mes))
            return BadRequestResponse("Formato inválido. Use yyyy-MM (ex: 2025-06).", "mesReferencia");
        // Uma única validação (CC-10): o mês anterior e o seguinte precisam existir no calendário.
        return mes.Year is < 2 or > 9998
            ? BadRequestResponse("Mês fora do intervalo suportado.", "mesReferencia")
            : null;
    }
}
