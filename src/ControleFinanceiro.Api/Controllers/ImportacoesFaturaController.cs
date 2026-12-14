using ControleFinanceiro.Api.Configuration;
using ControleFinanceiro.Application.Conciliacao;
using ControleFinanceiro.Application.Financeiro.Importacao;
using ControleFinanceiro.Contracts.Conciliacao;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace ControleFinanceiro.Api.Controllers;

/// <summary>
/// Entrada única da importação de fatura: o arquivo (PDF, CSV ou OFX) é enviado sem escolher cartão
/// nem fatura; o processamento roda em segundo plano e a tela acompanha pelo GET.
/// </summary>
[ApiController]
[Authorize]
[Route("api/v1/faturas/importacoes")]
public sealed class ImportacoesFaturaController(ImportacaoFaturaAppService service) : ApiControllerBase
{
    [HttpPost]
    [ControleFinanceiro.Api.Filters.RequireFamiliaId]
    [EnableRateLimiting(RateLimitPolicies.UploadPolicy)]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(PdfFaturaUpload.MaxRequestBytes)]
    [RequestFormLimits(MultipartBodyLengthLimit = PdfFaturaUpload.MaxRequestBytes)]
    [ProducesResponseType(typeof(ImportacaoFaturaResponse), StatusCodes.Status202Accepted)]
    public async Task<ActionResult<ImportacaoFaturaResponse>> Enviar(IFormFile arquivo, CancellationToken ct,
        [FromForm] string? senha = null, [FromForm] Guid? cartaoId = null, [FromForm] Guid? faturaId = null)
    {
        await using var stream = arquivo.OpenReadStream();
        var result = await service.EnviarAsync(arquivo.FileName, arquivo.ContentType, stream, senha, cartaoId, faturaId, ct);
        return result is null ? NotFoundResponse() : AcceptedAtAction(nameof(Obter), new { id = result.Id }, result);
    }

    [HttpGet("{id:guid}")]
    [ProducesResponseType(typeof(ImportacaoFaturaResponse), StatusCodes.Status200OK)]
    public async Task<ActionResult<ImportacaoFaturaResponse>> Obter(Guid id, CancellationToken ct)
    {
        var result = await service.ObterAsync(id, ct);
        return result is null ? NotFoundResponse() : Ok(result);
    }

    /// <summary>Continua um envio que parou pedindo o cartão (ambiguidade) ou a senha do PDF.</summary>
    [HttpPost("{id:guid}/retomar")]
    [ProducesResponseType(typeof(ImportacaoFaturaResponse), StatusCodes.Status202Accepted)]
    public async Task<ActionResult<ImportacaoFaturaResponse>> Retomar(Guid id, RetomarImportacaoFaturaRequest request, CancellationToken ct)
    {
        var result = await service.RetomarAsync(id, request, ct);
        return result is null ? NotFoundResponse() : AcceptedAtAction(nameof(Obter), new { id = result.Id }, result);
    }

    /// <summary>
    /// Cancela um envio que ainda não terminou (na fila, processando ou aguardando cartão/senha). O
    /// status passa a "falhou" com <c>erro.codigo = "IMPORTACAO_CANCELADA"</c>. Cancelar de novo
    /// devolve o mesmo estado; envio já concluído ou com outra falha responde 422.
    /// </summary>
    [HttpPost("{id:guid}/cancelar")]
    [ProducesResponseType(typeof(ImportacaoFaturaResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ControleFinanceiro.Contracts.Errors.ApiErrorResponse), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ControleFinanceiro.Contracts.Errors.ApiErrorResponse), StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<ImportacaoFaturaResponse>> Cancelar(Guid id, CancellationToken ct)
    {
        var result = await service.CancelarAsync(id, ct);
        return result is null ? NotFoundResponse() : Ok(result);
    }
}
