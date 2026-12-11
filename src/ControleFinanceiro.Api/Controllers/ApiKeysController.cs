using ControleFinanceiro.Application.Identidade;
using ControleFinanceiro.Contracts.Auth;
using ControleFinanceiro.Contracts.Errors;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using System.Security.Claims;

namespace ControleFinanceiro.Api.Controllers;

[ApiController]
[ControleFinanceiro.Api.Filters.PermiteVisualizador]
[Authorize]
[EnableRateLimiting("Strict")]
[Route("api/v1/api-keys")]
public sealed class ApiKeysController(ApiKeyAppService service) : ApiControllerBase
{
    // Chaves de API nunca gerenciam chaves de API: uma chave roubada não pode
    // criar, listar nem revogar outras chaves (persistência de privilégio).
    //
    // A restrição é feita pelo claim "auth_method", emitido apenas pelo
    // ApiKeyAuthenticationHandler, e não por
    // [Authorize(AuthenticationSchemes = JwtBearerDefaults.AuthenticationScheme)]:
    // o esquema JwtBearer ("Bearer") só é registrado quando Auth:Mode é
    // JwtBearer/SelfJwt; em Development — modo usado pelos testes de integração
    // e pelo desenvolvimento local — apenas o esquema Development existe, então
    // fixar "Bearer" quebraria esses ambientes. JWTs emitidos pelo servidor
    // nunca carregam o claim "auth_method", então apenas chamadas autenticadas
    // por X-Api-Key são rejeitadas aqui, com 403.
    private bool AutenticadoPorApiKey() =>
        string.Equals(User.FindFirst("auth_method")?.Value, "api_key", StringComparison.OrdinalIgnoreCase);

    [HttpPost]
    [ProducesResponseType(typeof(ApiKeyCriadaResponse), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<ApiKeyCriadaResponse>> Criar(
        [FromBody] CriarApiKeyRequest request,
        CancellationToken cancellationToken)
    {
        if (AutenticadoPorApiKey())
            return Forbid();

        var response = await service.CriarAsync(request, cancellationToken);
        return CreatedAtAction(nameof(Listar), response);
    }

    [HttpGet]
    [ProducesResponseType(typeof(IReadOnlyList<ApiKeyResponse>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<ApiKeyResponse>>> Listar(CancellationToken cancellationToken)
    {
        if (AutenticadoPorApiKey())
            return Forbid();

        return Ok(await service.ListarAsync(cancellationToken));
    }

    [HttpDelete("{id:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Revogar(Guid id, CancellationToken cancellationToken)
    {
        if (AutenticadoPorApiKey())
            return Forbid();

        var revogada = await service.RevogarAsync(id, cancellationToken);
        return revogada ? NoContent() : NotFoundResponse("API Key não encontrada.");
    }
}
