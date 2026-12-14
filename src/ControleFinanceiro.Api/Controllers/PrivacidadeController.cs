using ControleFinanceiro.Api.Authentication;
using ControleFinanceiro.Api.Configuration;
using ControleFinanceiro.Application.Privacidade;
using ControleFinanceiro.Contracts.Auth;
using ControleFinanceiro.Contracts.Errors;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;

namespace ControleFinanceiro.Api.Controllers;

/// <summary>
/// Direitos do titular (LGPD): exportação e exclusão. Tudo sob o limite "Strict" (5 por minuto).
/// O que é apagado, anonimizado e mantido está em <c>docs/PRIVACIDADE_E_LGPD.md</c>.
/// </summary>
[ApiController]
[ControleFinanceiro.Api.Filters.PermiteVisualizador]
[Authorize]
[EnableRateLimiting("Strict")]
[Route("api/v1/privacidade")]
public sealed class PrivacidadeController(
    PrivacidadeAppService service,
    RefreshTokenCookie refreshTokenCookie,
    IOptions<AuthOptions> authOptions) : ApiControllerBase
{
    /// <summary>Com login pelo Google, as exclusões pedem um id_token recente da mesma conta.</summary>
    private bool ExigirReautenticacao => authOptions.Value.Mode == AuthOptions.SelfJwtMode;

    /// <summary>
    /// Exporta, em JSON, os dados pessoais do usuário autenticado: perfil, participações em
    /// famílias, sessões, WhatsApp, notificações, inscrições de push, conversas com o assistente e
    /// convites. Não aceita API key.
    /// </summary>
    [HttpGet("exportacao")]
    [Produces("application/json")]
    [ProducesResponseType(typeof(FileContentResult), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> ExportarMeusDados(CancellationToken cancellationToken)
    {
        var conteudo = await service.ExportarMeusDadosAsync(cancellationToken);
        return File(conteudo, "application/json", $"meus-dados-{DateTime.UtcNow:yyyyMMdd-HHmmss}.json");
    }

    /// <summary>
    /// Exporta os dados da família corrente em um ZIP (<c>manifesto.json</c>, um JSON por tabela em
    /// <c>dados/</c> e os anexos em <c>anexos/</c>). Só o administrador da família.
    /// </summary>
    [HttpGet("exportacao/familia")]
    [Produces("application/zip")]
    [ProducesResponseType(typeof(FileStreamResult), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> ExportarFamilia(CancellationToken cancellationToken)
    {
        // Arquivo temporário apagado ao fechar: o ZIP pode levar os anexos e não deve ficar em memória.
        var arquivo = new FileStream(
            Path.Combine(Path.GetTempPath(), $"cf-exportacao-{Guid.NewGuid():N}.zip"),
            FileMode.CreateNew,
            FileAccess.ReadWrite,
            FileShare.None,
            81920,
            FileOptions.DeleteOnClose | FileOptions.Asynchronous);
        try
        {
            var nome = await service.ExportarFamiliaAsync(arquivo, cancellationToken);
            arquivo.Position = 0;
            return File(arquivo, "application/zip", nome);
        }
        catch
        {
            await arquivo.DisposeAsync();
            throw;
        }
    }

    /// <summary>
    /// Exclui a conta do usuário autenticado (Art. 18, LGPD). Exige <c>confirmacao</c> igual ao
    /// e-mail da conta e, com login pelo Google, <c>idToken</c> emitido há no máximo 10 minutos para
    /// a mesma conta. Anonimiza o usuário, encerra as sessões, remove as participações e os dados
    /// pessoais; a família que fica sem membros é expurgada. Único administrador de família com
    /// outros membros recebe 422 e precisa transferir a administração (ou excluir a família) antes.
    /// </summary>
    [HttpPost("exclusao-conta")]
    [ProducesResponseType(typeof(ExclusaoDadosResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<ExclusaoDadosResponse>> ExcluirConta(
        [FromBody] ExcluirContaRequest request, CancellationToken cancellationToken)
    {
        var resposta = await service.SolicitarEsquecimentoAsync(request, ExigirReautenticacao, cancellationToken);
        refreshTokenCookie.Limpar(Response);
        return Ok(resposta);
    }

    /// <summary>
    /// Exclui a família (workspace) corrente com todos os dados. Só o administrador. Exige
    /// <c>confirmacao</c> igual ao nome da família e a mesma reautenticação da exclusão de conta.
    /// Os demais membros perdem o acesso; as contas de usuário continuam existindo.
    /// </summary>
    [HttpPost("exclusao-familia")]
    [ProducesResponseType(typeof(ExclusaoDadosResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ExclusaoDadosResponse>> ExcluirFamilia(
        [FromBody] ExcluirFamiliaRequest request, CancellationToken cancellationToken) =>
        Ok(await service.ExcluirFamiliaAsync(request, ExigirReautenticacao, cancellationToken));
}
