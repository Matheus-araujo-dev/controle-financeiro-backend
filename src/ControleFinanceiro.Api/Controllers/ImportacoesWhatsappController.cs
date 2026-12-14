using ControleFinanceiro.Application.ImportacoesWhatsapp;
using ControleFinanceiro.Contracts.Common;
using ControleFinanceiro.Contracts.Errors;
using ControleFinanceiro.Contracts.ImportacoesWhatsapp;
using ControleFinanceiro.Api.Filters;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace ControleFinanceiro.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/v1/importacoes-whatsapp")]
public sealed class ImportacoesWhatsappController(
    ImportacoesWhatsappAppService service,
    IImportacaoWhatsappDocumentoQueryService documentos) : ApiControllerBase
{
    [HttpGet]
    [ProducesResponseType(typeof(PagedResult<ImportacaoWhatsappResumoResponse>), StatusCodes.Status200OK)]
    public async Task<ActionResult<PagedResult<ImportacaoWhatsappResumoResponse>>> Listar(
        [FromQuery] ImportacaoWhatsappListQueryRequest query,
        CancellationToken cancellationToken)
    {
        return Ok(await service.ListarAsync(query, cancellationToken));
    }

    [HttpGet("{id:guid}")]
    [ProducesResponseType(typeof(ImportacaoWhatsappDetalheResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ImportacaoWhatsappDetalheResponse>> ObterPorId(Guid id, CancellationToken cancellationToken)
    {
        var response = await service.ObterPorIdAsync(id, cancellationToken);
        return response is null ? NotFoundResponse() : Ok(response);
    }

    /// <summary>
    /// UX-W-23: baixa o documento original da importação (só da família corrente). Sempre como anexo,
    /// com nome sanitizado e tipo restrito a formatos conhecidos; 404 se o arquivo já foi removido
    /// pela retenção de 90 dias ou se a importação veio só como texto.
    /// </summary>
    [HttpGet("{id:guid}/documento")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> BaixarDocumento(Guid id, CancellationToken cancellationToken)
    {
        var documento = await documentos.ObterDocumentoAsync(id, cancellationToken);
        if (documento is null) return NotFoundResponse();
        if (documento.Conteudo is null) return NotFoundResponse(DocumentoImportacaoWhatsappResult.MensagemArquivoIndisponivel);

        return File(documento.Conteudo, documento.ContentType, documento.NomeArquivo, enableRangeProcessing: true);
    }

    [HttpPost("webhook")]
    [AllowAnonymous]
    [ValidateWebhookSignature]
    [EnableRateLimiting("Strict")]
    [RequestSizeLimit(10 * 1024 * 1024)]
    [ProducesResponseType(typeof(ImportacaoWhatsappDetalheResponse), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<ImportacaoWhatsappDetalheResponse>> ReceberWebhook(
        [FromBody] ReceberImportacaoWhatsappWebhookRequest request,
        CancellationToken cancellationToken)
    {
        var response = await service.ReceberWebhookAsync(request, cancellationToken);
        return CreatedAtAction(nameof(ObterPorId), new { id = response.Id }, response);
    }

    [HttpPost("{id:guid}/reprocessar")]
    [ProducesResponseType(typeof(ImportacaoWhatsappDetalheResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ImportacaoWhatsappDetalheResponse>> Reprocessar(Guid id, CancellationToken cancellationToken)
    {
        var response = await service.ReprocessarAsync(id, cancellationToken);
        return response is null ? NotFoundResponse() : Ok(response);
    }

    [HttpPost("{id:guid}/confirmar")]
    [ProducesResponseType(typeof(ImportacaoWhatsappDetalheResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<ImportacaoWhatsappDetalheResponse>> ConfirmarImportacao(
        Guid id,
        [FromBody] AprovarImportacaoWhatsappRequest? request,
        CancellationToken cancellationToken)
    {
        var response = await service.AprovarImportacaoAsync(id, request, cancellationToken);
        return response is null ? NotFoundResponse() : Ok(response);
    }

    [HttpPost("{id:guid}/completar-fechamento-fatura")]
    [ProducesResponseType(typeof(ImportacaoWhatsappDetalheResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<ImportacaoWhatsappDetalheResponse>> CompletarFechamentoFatura(
        Guid id,
        [FromBody] AprovarImportacaoWhatsappRequest request,
        CancellationToken cancellationToken)
    {
        var response = await service.CompletarFechamentoFaturaAsync(id, request, cancellationToken);
        return response is null ? NotFoundResponse() : Ok(response);
    }

    [HttpPost("{id:guid}/reabrir")]
    [ProducesResponseType(typeof(ImportacaoWhatsappDetalheResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<ImportacaoWhatsappDetalheResponse>> ReabrirImportacao(Guid id, CancellationToken cancellationToken)
    {
        var response = await service.ReabrirImportacaoAsync(id, cancellationToken);
        return response is null ? NotFoundResponse() : Ok(response);
    }

    /// <summary>
    /// Exclui a importação, os itens e o arquivo recebido. Recusa (400) se ela já gerou
    /// lançamentos financeiros — apagar a importação não apaga lançamento.
    /// </summary>
    [HttpDelete("{id:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Excluir(Guid id, CancellationToken cancellationToken)
    {
        var excluida = await service.ExcluirAsync(id, cancellationToken);
        return excluida ? NoContent() : NotFoundResponse();
    }

    [HttpPost("itens/{id:guid}/confirmar")]
    [ProducesResponseType(typeof(ImportacaoWhatsappDetalheResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<ImportacaoWhatsappDetalheResponse>> Confirmar(
        Guid id,
        [FromBody] RevisarItemImportadoWhatsappRequest request,
        CancellationToken cancellationToken)
    {
        var response = await service.ConfirmarItemAsync(id, request, cancellationToken);
        return response is null ? NotFoundResponse() : Ok(response);
    }

    [HttpPost("itens/{id:guid}/rejeitar")]
    [ProducesResponseType(typeof(ImportacaoWhatsappDetalheResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<ImportacaoWhatsappDetalheResponse>> Rejeitar(
        Guid id,
        [FromBody] RevisarItemImportadoWhatsappRequest request,
        CancellationToken cancellationToken)
    {
        var response = await service.RejeitarItemAsync(id, request, cancellationToken);
        return response is null ? NotFoundResponse() : Ok(response);
    }
}
