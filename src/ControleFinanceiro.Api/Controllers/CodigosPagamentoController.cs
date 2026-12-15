using ControleFinanceiro.Api.Configuration;
using ControleFinanceiro.Application.Financeiro.CodigosPagamento;
using ControleFinanceiro.Contracts.Errors;
using ControleFinanceiro.Contracts.Financeiro.Common;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace ControleFinanceiro.Api.Controllers;

/// <summary>Códigos de pagamento (Pix e boleto): análise de um código e leitura a partir de um PDF.</summary>
[ApiController]
[Authorize]
[Route("api/v1/codigos-pagamento")]
public sealed class CodigosPagamentoController(CodigoPagamentoExtracaoService service) : ApiControllerBase
{
    /// <summary>
    /// Detecta o tipo do código (Pix copia-e-cola, chave Pix, boleto), normaliza e devolve valor e
    /// vencimento quando o código traz. Código inválido volta com <c>valido = false</c> e o motivo.
    /// </summary>
    [HttpPost("analisar")]
    [ProducesResponseType(typeof(CodigoPagamentoAnaliseResponse), StatusCodes.Status200OK)]
    public ActionResult<CodigoPagamentoAnaliseResponse> Analisar([FromBody] AnalisarCodigoPagamentoRequest request) =>
        Ok(service.Analisar(request));

    /// <summary>
    /// Procura códigos no texto de um PDF (linhas digitáveis e Pix copia-e-cola impressos) e em
    /// <c>textos</c> lidos no navegador (ex.: QR Codes decodificados da página ou de uma imagem).
    /// </summary>
    [HttpPost("extrair")]
    [EnableRateLimiting(RateLimitPolicies.UploadPolicy)]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(11 * 1024 * 1024)]
    [ProducesResponseType(typeof(ExtrairCodigosPagamentoResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<ExtrairCodigosPagamentoResponse>> Extrair(
        IFormFile? arquivo,
        [FromForm] string[]? textos,
        CancellationToken cancellationToken)
    {
        if (arquivo is null && (textos is null || textos.Length == 0))
            return BadRequestResponse("Envie um PDF ou os códigos lidos do arquivo.", "arquivo");
        if (arquivo is not null && arquivo.Length > 10 * 1024 * 1024)
            return BadRequestResponse("O PDF deve ter no máximo 10 MB.", "arquivo");
        if (arquivo is not null && !EhPdf(arquivo))
            return BadRequestResponse("Envie um arquivo PDF. Imagens são lidas no navegador.", "arquivo");

        if (arquivo is null) return Ok(service.Extrair(null, textos));
        await using var original = arquivo.OpenReadStream();
        using var memoria = new MemoryStream();
        await original.CopyToAsync(memoria, cancellationToken);
        memoria.Position = 0;
        return Ok(service.Extrair(memoria, textos));
    }

    private static bool EhPdf(IFormFile arquivo) =>
        string.Equals(arquivo.ContentType, "application/pdf", StringComparison.OrdinalIgnoreCase)
        || arquivo.FileName.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase);
}
