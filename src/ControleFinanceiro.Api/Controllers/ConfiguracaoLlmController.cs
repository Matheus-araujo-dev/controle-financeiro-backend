using ControleFinanceiro.Application.FinanceAI;
using ControleFinanceiro.Contracts.Errors;
using ControleFinanceiro.Contracts.FinanceAI;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace ControleFinanceiro.Api.Controllers;

[ApiController]
[ControleFinanceiro.Api.Filters.PermiteVisualizador]
[Authorize]
[EnableRateLimiting("Strict")]
[Route("api/v1/llm/configuracao")]
public sealed class ConfiguracaoLlmController(ConfiguracaoLlmAppService service) : ApiControllerBase
{
    // Chaves de API nunca gerenciam a configuração da LLM: uma chave roubada
    // não poderia trocar o provedor nem cadastrar uma chave de outro provedor.
    // Mesmo padrão do ApiKeysController (claim "auth_method", emitido apenas
    // pelo ApiKeyAuthenticationHandler).
    private bool AutenticadoPorApiKey() =>
        string.Equals(User.FindFirst("auth_method")?.Value, "api_key", StringComparison.OrdinalIgnoreCase);

    [HttpGet]
    [ProducesResponseType(typeof(ConfiguracaoLlmResponse), StatusCodes.Status200OK)]
    public async Task<ActionResult<ConfiguracaoLlmResponse>> Obter(CancellationToken cancellationToken)
    {
        if (AutenticadoPorApiKey())
            return Forbid();

        return Ok(await service.ObterAsync(cancellationToken));
    }

    [HttpPut]
    [ProducesResponseType(typeof(ConfiguracaoLlmResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<ConfiguracaoLlmResponse>> Salvar(
        [FromBody] SalvarConfiguracaoLlmRequest request,
        CancellationToken cancellationToken)
    {
        if (AutenticadoPorApiKey())
            return Forbid();

        return Ok(await service.SalvarAsync(request, cancellationToken));
    }

    [HttpDelete]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Remover(CancellationToken cancellationToken)
    {
        if (AutenticadoPorApiKey())
            return Forbid();

        await service.RemoverAsync(cancellationToken);
        return NoContent();
    }
}
