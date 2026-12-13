using ControleFinanceiro.Api.Authentication;
using ControleFinanceiro.Application.Identidade;
using ControleFinanceiro.Contracts.Auth;
using ControleFinanceiro.Contracts.Errors;
using ControleFinanceiro.Contracts.Familias;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace ControleFinanceiro.Api.Controllers;

[ApiController]
[ControleFinanceiro.Api.Filters.PermiteVisualizador]
[Authorize]
[EnableRateLimiting("Standard")]
[Route("api/v1/familias")]
public sealed class FamiliasController(FamiliaAppService familiaAppService, RefreshTokenCookie refreshTokenCookie) : ApiControllerBase
{
    [HttpGet]
    [ProducesResponseType(typeof(IReadOnlyList<ParticipacaoFamiliaResponse>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<ParticipacaoFamiliaResponse>>> ListarMinhasFamilias(CancellationToken cancellationToken)
    {
        var response = await familiaAppService.ListarMinhasFamiliasAsync(cancellationToken);
        return Ok(response);
    }

    [HttpPost]
    [ProducesResponseType(typeof(SelecionarFamiliaResponse), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<SelecionarFamiliaResponse>> CriarWorkspace(
        [FromBody] CriarWorkspaceRequest request,
        CancellationToken cancellationToken)
    {
        var response = await familiaAppService.CriarWorkspaceAsync(request.Nome, cancellationToken);
        refreshTokenCookie.Definir(Response, response.RefreshToken);
        return StatusCode(StatusCodes.Status201Created, new SelecionarFamiliaResponse(response with { RefreshToken = string.Empty }));
    }

    [HttpGet("minha")]
    [ProducesResponseType(typeof(FamiliaDetalheResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<FamiliaDetalheResponse>> ObterMinhaFamilia(CancellationToken cancellationToken)
    {
        var response = await familiaAppService.ObterMinhaFamiliaAsync(cancellationToken);
        return response is null ? NotFoundResponse("Família não encontrada.") : Ok(response);
    }

    [HttpPut("minha")]
    [ProducesResponseType(typeof(FamiliaDetalheResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<FamiliaDetalheResponse>> Renomear(
        [FromBody] RenomearFamiliaRequest request,
        CancellationToken cancellationToken)
    {
        var response = await familiaAppService.RenomearAsync(request.Nome, cancellationToken);
        return response is null ? NotFoundResponse("Família não encontrada.") : Ok(response);
    }

    [HttpPost("{id:guid}/selecionar")]
    [ProducesResponseType(typeof(SelecionarFamiliaResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<SelecionarFamiliaResponse>> SelecionarFamiliaAtiva(Guid id, CancellationToken cancellationToken)
    {
        var response = await familiaAppService.SelecionarFamiliaAtivaAsync(id, cancellationToken);
        if (response is null)
        {
            return NotFoundResponse("Participação não encontrada.");
        }

        refreshTokenCookie.Definir(Response, response.RefreshToken);
        return Ok(new SelecionarFamiliaResponse(response with { RefreshToken = string.Empty }));
    }

    [HttpPost("convites")]
    [ProducesResponseType(typeof(ConviteCriadoResponse), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<ConviteCriadoResponse>> CriarConvite(
        [FromBody] CriarConviteFamiliaRequest request,
        CancellationToken cancellationToken)
    {
        var response = await familiaAppService.CriarConviteAsync(request, cancellationToken);
        return StatusCode(StatusCodes.Status201Created, response);
    }

    [HttpDelete("convites/{id:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> RevogarConvite(Guid id, CancellationToken cancellationToken)
    {
        var revogado = await familiaAppService.RevogarConviteAsync(id, cancellationToken);
        return revogado ? NoContent() : NotFoundResponse("Convite não encontrado.");
    }

    /// <summary>
    /// UX-W-29: gera um link novo para um convite pendente ou expirado (só administrador). O link
    /// anterior deixa de valer e o token novo só aparece nesta resposta.
    /// </summary>
    [HttpPost("convites/{id:guid}/regenerar-link")]
    [ProducesResponseType(typeof(ConviteCriadoResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ConviteCriadoResponse>> RegenerarLinkConvite(Guid id, CancellationToken cancellationToken)
    {
        var response = await familiaAppService.RegenerarLinkConviteAsync(id, cancellationToken);
        return response is null ? NotFoundResponse("Convite não encontrado.") : Ok(response);
    }

    [AllowAnonymous]
    [HttpGet("convites/{token}")]
    [ProducesResponseType(typeof(ConviteDetalhePublicoResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ConviteDetalhePublicoResponse>> ObterConvite(
        string token,
        CancellationToken cancellationToken)
    {
        var response = await familiaAppService.ObterConvitePorTokenAsync(token, cancellationToken);
        return response is null ? NotFoundResponse("Convite não encontrado.") : Ok(response);
    }

    [HttpPost("convites/{token}/aceitar")]
    [ProducesResponseType(typeof(FamiliaDetalheResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<FamiliaDetalheResponse>> AceitarConvite(
        string token,
        CancellationToken cancellationToken)
    {
        var response = await familiaAppService.AceitarConviteAsync(token, cancellationToken);
        return response is null
            ? NotFoundResponse("Convite inválido ou expirado.")
            : Ok(response);
    }

    /// <summary>Convites pendentes para o e-mail do usuário logado (aceite explícito, SEG-22).</summary>
    [HttpGet("convites-recebidos")]
    [ProducesResponseType(typeof(IReadOnlyList<ConviteRecebidoResponse>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<ConviteRecebidoResponse>>> ListarConvitesRecebidos(CancellationToken cancellationToken)
    {
        return Ok(await familiaAppService.ListarConvitesRecebidosAsync(cancellationToken));
    }

    [HttpPost("convites-recebidos/{id:guid}/aceitar")]
    [ProducesResponseType(typeof(FamiliaDetalheResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<FamiliaDetalheResponse>> AceitarConviteRecebido(Guid id, CancellationToken cancellationToken)
    {
        var response = await familiaAppService.AceitarConviteRecebidoAsync(id, cancellationToken);
        return response is null
            ? NotFoundResponse("Convite inválido ou expirado.")
            : Ok(response);
    }

    [HttpPost("minha/seed-contas-gerenciais")]
    [ProducesResponseType(typeof(object), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> SeedContasGerenciaisPadrao(CancellationToken cancellationToken)
    {
        var criadas = await familiaAppService.SeedContasGerenciaisPadraoAsync(cancellationToken);
        return Ok(new { criadas, mensagem = criadas > 0 ? $"{criadas} contas gerenciais criadas." : "Contas gerenciais ja existem para esta familia." });
    }

    [HttpPut("membros/{id:guid}/papel")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> AlterarPapelMembro(
        Guid id,
        [FromBody] AlterarPapelMembroRequest request,
        CancellationToken cancellationToken)
    {
        var alterado = await familiaAppService.AlterarPapelMembroAsync(id, request.Papel, cancellationToken);
        return alterado ? NoContent() : NotFoundResponse("Membro não encontrado.");
    }

    [HttpDelete("membros/{id:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> RemoverMembro(Guid id, CancellationToken cancellationToken)
    {
        var removido = await familiaAppService.RemoverMembroAsync(id, cancellationToken);
        return removido ? NoContent() : NotFoundResponse("Membro não encontrado.");
    }
}
