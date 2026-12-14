using ControleFinanceiro.Api.Filters;
using ControleFinanceiro.Application.Common.Alertas;
using ControleFinanceiro.Application.Notificacoes;
using ControleFinanceiro.Contracts.Alertas;
using ControleFinanceiro.Contracts.Errors;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace ControleFinanceiro.Api.Controllers;

/// <summary>Controller fino: regras e padrões ficam no <see cref="NotificacaoAppService"/> (ARQ-10).</summary>
[ApiController]
[ControleFinanceiro.Api.Filters.PermiteVisualizador]
[Authorize]
[EnableRateLimiting("Relaxed")]
[Route("api/v1/alertas")]
public sealed class AlertasController(
    NotificacaoAppService notificacoes,
    IPushAlertaService pushService) : ApiControllerBase
{
    // ── Configuração de notificações (email + push) ──────────────────────────

    [HttpGet("configuracao")]
    [ProducesResponseType(typeof(ConfiguracaoNotificacaoResponse), StatusCodes.Status200OK)]
    public async Task<ActionResult<ConfiguracaoNotificacaoResponse>> ObterConfiguracao(
        CancellationToken cancellationToken) =>
        Ok(await notificacoes.ObterConfiguracaoAsync(cancellationToken));

    [HttpPut("configuracao")]
    [RequireFamiliaId]
    [ProducesResponseType(typeof(ConfiguracaoNotificacaoResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<ConfiguracaoNotificacaoResponse>> SalvarConfiguracao(
        [FromBody] SalvarConfiguracaoNotificacaoRequest request,
        CancellationToken cancellationToken) =>
        Ok(await notificacoes.SalvarConfiguracaoAsync(request, cancellationToken));

    // ── Web Push subscriptions ───────────────────────────────────────────────

    [HttpGet("push/vapid-key")]
    [ProducesResponseType(typeof(VapidPublicKeyResponse), StatusCodes.Status200OK)]
    public ActionResult<VapidPublicKeyResponse> ObterVapidPublicKey() =>
        Ok(new VapidPublicKeyResponse(pushService.GetVapidPublicKey()));

    [HttpGet("push/subscriptions")]
    [ProducesResponseType(typeof(List<PushSubscriptionResponse>), StatusCodes.Status200OK)]
    public async Task<ActionResult<List<PushSubscriptionResponse>>> ListarSubscriptions(
        CancellationToken cancellationToken) =>
        Ok(await notificacoes.ListarSubscriptionsAsync(cancellationToken));

    [HttpPost("push/subscriptions")]
    [RequireFamiliaId]
    [ProducesResponseType(typeof(PushSubscriptionResponse), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<PushSubscriptionResponse>> RegistrarSubscription(
        [FromBody] RegistrarPushSubscriptionRequest request,
        CancellationToken cancellationToken)
    {
        var (inscricao, criada) = await notificacoes.RegistrarSubscriptionAsync(request, cancellationToken);
        return criada ? CreatedAtAction(nameof(ListarSubscriptions), inscricao) : Ok(inscricao);
    }

    /// <summary>
    /// Remove a inscrição de push do dispositivo atual, identificado pelo endpoint (chamado no
    /// logout). Só alcança inscrições do próprio usuário; responde 204 mesmo se não houver nenhuma.
    /// </summary>
    [HttpPost("push/subscriptions/remover-dispositivo")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> RemoverSubscriptionDoDispositivo(
        [FromBody] RemoverPushSubscriptionDoDispositivoRequest request,
        CancellationToken cancellationToken)
    {
        await notificacoes.RemoverSubscriptionDoDispositivoAsync(request.Endpoint, cancellationToken);
        return NoContent();
    }

    [HttpDelete("push/subscriptions/{id:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> RemoverSubscription(
        Guid id,
        CancellationToken cancellationToken) =>
        await notificacoes.RemoverSubscriptionAsync(id, cancellationToken) ? NoContent() : NotFoundResponse();
}
