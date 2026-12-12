using ControleFinanceiro.Api.Configuration;
using ControleFinanceiro.Api.Filters;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.FinanceAI;
using ControleFinanceiro.Contracts.Agente;
using ControleFinanceiro.Contracts.Errors;
using ControleFinanceiro.Domain.FinanceAI;
using ControleFinanceiro.Infrastructure.FinanceAI;
using ControleFinanceiro.SharedKernel.Abstractions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace ControleFinanceiro.Api.Controllers;

[ApiController]
[ControleFinanceiro.Api.Filters.PermiteVisualizador]
[Authorize]
[Route("api/v1/perfil/whatsapp")]
public sealed class PerfilWhatsappController(
    IAppDbContext db,
    ICurrentUser currentUser,
    IWhatsappOutboundService whatsappOutbound,
    IWhatsappVinculoService vinculo,
    IOptions<WhatsappBridgeOptions> bridgeOptions) : ApiControllerBase
{
    [HttpGet]
    [ProducesResponseType(typeof(WhatsappPerfilResponse), StatusCodes.Status200OK)]
    public async Task<ActionResult<WhatsappPerfilResponse>> ObterStatus(CancellationToken cancellationToken)
    {
        var usuarioId = ResolverUsuarioId();
        if (usuarioId is null) return Unauthorized();

        var wup = await db.WhatsappUsuarios
            .AsNoTracking()
            .FirstOrDefaultAsync(w => w.UsuarioId == usuarioId.Value, cancellationToken);

        if (wup is null)
            return Ok(new WhatsappPerfilResponse(null, false, null));

        return Ok(Projetar(wup));
    }

    private static WhatsappPerfilResponse Projetar(WhatsappUsuario wup) =>
        new(wup.Telefone, wup.Ativo, wup.VerificadoEm, wup.VerificacaoPendente);

    [HttpPut]
    [RequireFamiliaId]
    [ProducesResponseType(typeof(WhatsappPerfilResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<WhatsappPerfilResponse>> Registrar(
        [FromBody] WhatsappRegistrarRequest request,
        CancellationToken cancellationToken)
    {
        var usuarioId = ResolverUsuarioId();
        if (usuarioId is null) return Unauthorized();

        var telefone = WhatsappUsuario.NormalizarTelefone(request.Telefone);
        if (string.IsNullOrEmpty(telefone) || telefone.Length < 10)
            return BadRequestResponse("Número de telefone inválido.", "telefone");

        // O número só fica ativo depois que o dono devolve, pelo próprio WhatsApp, o
        // código enviado a ele (SEG-04).
        var wup = await vinculo.SolicitarAsync(
            currentUser.FamiliaId!.Value, usuarioId.Value, telefone, currentUser.UserEmail, cancellationToken);

        return Ok(Projetar(wup));
    }

    [HttpDelete]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Desativar(CancellationToken cancellationToken)
    {
        var usuarioId = ResolverUsuarioId();
        if (usuarioId is null) return Unauthorized();

        var wup = await db.WhatsappUsuarios
            .FirstOrDefaultAsync(w => w.UsuarioId == usuarioId.Value, cancellationToken);

        if (wup is not null)
        {
            wup.Desativar();
            await db.SaveChangesAsync(cancellationToken);
        }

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
        if (string.Equals(User.FindFirst("auth_method")?.Value, "api_key", StringComparison.OrdinalIgnoreCase))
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
    public async Task<ActionResult<WhatsappAlertasResponse>> ObterAlertas(CancellationToken cancellationToken)
    {
        var usuarioId = ResolverUsuarioId();
        if (usuarioId is null) return Unauthorized();

        var cfg = await db.WhatsappConfigAlertas
            .AsNoTracking()
            .FirstOrDefaultAsync(c => c.UsuarioId == usuarioId.Value, cancellationToken);

        if (cfg is null)
            return Ok(new WhatsappAlertasResponse(true, 3, false, false));

        return Ok(new WhatsappAlertasResponse(
            cfg.ReceberVencimento,
            cfg.DiasAntecedenciaVencimento,
            cfg.ReceberLimiteCategoria,
            cfg.ReceberLimiteResponsavel));
    }

    [HttpPut("alertas")]
    [RequireFamiliaId]
    [ProducesResponseType(typeof(WhatsappAlertasResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<WhatsappAlertasResponse>> AtualizarAlertas(
        [FromBody] WhatsappAlertasRequest request,
        CancellationToken cancellationToken)
    {
        var usuarioId = ResolverUsuarioId();
        if (usuarioId is null) return Unauthorized();

        var cfg = await db.WhatsappConfigAlertas
            .FirstOrDefaultAsync(c => c.UsuarioId == usuarioId.Value, cancellationToken);

        if (cfg is null)
        {
            cfg = WhatsappConfigAlerta.CriarPadrao(currentUser.FamiliaId!.Value, usuarioId.Value);
            db.WhatsappConfigAlertas.Add(cfg);
        }

        cfg.Atualizar(
            request.ReceberVencimento,
            request.DiasAntecedenciaVencimento,
            request.ReceberLimiteCategoria,
            request.ReceberLimiteResponsavel);

        await db.SaveChangesAsync(cancellationToken);

        return Ok(new WhatsappAlertasResponse(
            cfg.ReceberVencimento,
            cfg.DiasAntecedenciaVencimento,
            cfg.ReceberLimiteCategoria,
            cfg.ReceberLimiteResponsavel));
    }

    private Guid? ResolverUsuarioId() =>
        Guid.TryParse(currentUser.UserId, out var id) ? id : null;
}
