using ControleFinanceiro.Api.Configuration;
using ControleFinanceiro.Api.Filters;
using ControleFinanceiro.Application.FinanceAI;
using ControleFinanceiro.Contracts.Agente;
using ControleFinanceiro.Contracts.Errors;
using ControleFinanceiro.Infrastructure.FinanceAI;
using ControleFinanceiro.SharedKernel.Abstractions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;

namespace ControleFinanceiro.Api.Controllers;

/// <summary>Controller fino: vínculo e preferências ficam no <see cref="PerfilWhatsappAppService"/> (ARQ-10).</summary>
[ApiController]
[ControleFinanceiro.Api.Filters.PermiteVisualizador]
[Authorize]
[Route("api/v1/perfil/whatsapp")]
public sealed class PerfilWhatsappController(
    PerfilWhatsappAppService perfil,
    ICurrentUser currentUser,
    IWhatsappOutboundService whatsappOutbound,
    IOptions<WhatsappBridgeOptions> bridgeOptions) : ApiControllerBase
{
    [HttpGet]
    [ProducesResponseType(typeof(WhatsappPerfilResponse), StatusCodes.Status200OK)]
    public async Task<ActionResult<WhatsappPerfilResponse>> ObterStatus(CancellationToken cancellationToken) =>
        Ok(await perfil.ObterStatusAsync(cancellationToken));

    [HttpPut]
    [RequireFamiliaId]
    // R2-BE-39: cada chamada pode mandar um código pelo número da ponte.
    [EnableRateLimiting(RateLimitPolicies.StrictPolicy)]
    [ProducesResponseType(typeof(WhatsappPerfilResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<WhatsappPerfilResponse>> Registrar(
        [FromBody] WhatsappRegistrarRequest request,
        CancellationToken cancellationToken) =>
        Ok(await perfil.RegistrarAsync(request, cancellationToken));

    [HttpDelete]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Desativar(CancellationToken cancellationToken)
    {
        await perfil.DesativarAsync(cancellationToken);
        return NoContent();
    }

    // ── QR Code do WhatsApp Bridge ──────────────────────────────────────────

    // A bridge é uma só para a instalação: quem lê o QR pode parear o próprio
    // WhatsApp como "número do bot" e receber as mensagens de todos (SEG-27).
    [HttpGet("qr")]
    [ApenasAdministrador]
    [EnableRateLimiting(RateLimitPolicies.StandardPolicy)]
    [ProducesResponseType(typeof(WhatsappBridgeQrResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    public async Task<ActionResult<WhatsappBridgeQrResponse>> ObterQr(CancellationToken cancellationToken)
    {
        // API key é credencial de integração, não de quem administra a instalação.
        if (currentUser.AutenticadoPorApiKey)
            return ForbiddenQr("O QR de pareamento não está disponível para API key.");

        // Com a lista configurada, só esses e-mails pareiam a bridge. Sem ela, vale o
        // papel Administrador da família (todo cadastro novo é administrador da própria).
        var permitidos = bridgeOptions.Value.EmailsAdministradores;
        if (permitidos.Count > 0
            && !permitidos.Contains(currentUser.UserEmail ?? string.Empty, StringComparer.OrdinalIgnoreCase))
        {
            return ForbiddenQr("Apenas os administradores da instalação podem parear o WhatsApp.");
        }

        var result = await whatsappOutbound.ObterQrAsync(cancellationToken);
        return Ok(result);
    }

    private ObjectResult ForbiddenQr(string mensagem) =>
        StatusCode(StatusCodes.Status403Forbidden, new ApiErrorResponse(
            "PERMISSAO_INSUFICIENTE", mensagem, new Dictionary<string, string[]>(), HttpContext.TraceIdentifier));

    // ── Configuração de alertas ──────────────────────────────────────────────

    [HttpGet("alertas")]
    [ProducesResponseType(typeof(WhatsappAlertasResponse), StatusCodes.Status200OK)]
    public async Task<ActionResult<WhatsappAlertasResponse>> ObterAlertas(CancellationToken cancellationToken) =>
        Ok(await perfil.ObterAlertasAsync(cancellationToken));

    [HttpPut("alertas")]
    [RequireFamiliaId]
    [ProducesResponseType(typeof(WhatsappAlertasResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<WhatsappAlertasResponse>> AtualizarAlertas(
        [FromBody] WhatsappAlertasRequest request,
        CancellationToken cancellationToken) =>
        Ok(await perfil.AtualizarAlertasAsync(request, cancellationToken));
}
