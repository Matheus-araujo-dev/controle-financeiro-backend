using ControleFinanceiro.Application.Privacidade;
using ControleFinanceiro.Contracts.Errors;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace ControleFinanceiro.Api.Controllers;

[ApiController]
[ControleFinanceiro.Api.Filters.PermiteVisualizador]
[Authorize]
[EnableRateLimiting("Strict")]
[Route("api/v1/privacidade")]
public sealed class PrivacidadeController(PrivacidadeAppService service) : ApiControllerBase
{
    /// <summary>
    /// Solicita o esquecimento dos dados pessoais do usuário autenticado (Art. 18, LGPD).
    /// Anonimiza o usuário, encerra as sessões (inclusive o access token em uso), remove a
    /// participação nas famílias e os dados pessoais ligados a ele. Família que fica sem membros é
    /// desativada e tem as API keys revogadas. Único administrador de família com outros membros
    /// recebe 422 e precisa transferir a administração antes.
    /// </summary>
    [HttpDelete("dados")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status422UnprocessableEntity)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> SolicitarEsquecimento(CancellationToken cancellationToken)
    {
        await service.SolicitarEsquecimentoAsync(cancellationToken);
        return NoContent();
    }
}
