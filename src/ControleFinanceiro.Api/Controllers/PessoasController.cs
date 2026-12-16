using ControleFinanceiro.Application.Cadastros.Pessoas;
using ControleFinanceiro.Contracts.Cadastros.Pessoas;
using ControleFinanceiro.Contracts.Common;
using ControleFinanceiro.Contracts.Errors;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ControleFinanceiro.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/v1/pessoas")]
public sealed class PessoasController(
    PessoaAppService service,
    PessoaResumoFinanceiroService resumoFinanceiroService,
    PessoaAvulsaAppService avulsas) : ApiControllerBase
{
    /// <summary>Usa um nome como pessoa: reaproveita a de mesmo nome (sem diferença de maiúsculas/acentos/espaços) ou cria uma avulsa.</summary>
    [HttpPost("avulsas")]
    [ProducesResponseType(typeof(PessoaAvulsaResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<PessoaAvulsaResponse>> UsarAvulsa(
        [FromBody] UsarPessoaAvulsaRequest request,
        CancellationToken cancellationToken) =>
        Ok(await avulsas.UsarAsync(request, cancellationToken));

    /// <summary>Promove uma avulsa a cadastrada (mesmo id; nenhum vínculo se perde).</summary>
    [HttpPost("{id:guid}/promover")]
    [ProducesResponseType(typeof(PessoaDetalheResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<PessoaDetalheResponse>> Promover(Guid id, CancellationToken cancellationToken)
    {
        var response = await avulsas.PromoverAsync(id, cancellationToken);
        return response is null ? NotFoundResponse() : Ok(response);
    }

    /// <summary>Junta a pessoa (avulsa ou cadastro duplicado) noutra: move todos os vínculos numa transação (contas de fatura/mês fechado só trocam de pessoa), registra a junção na auditoria e manda a origem para a lixeira. <c>?simular=true</c> é a prévia: referências por tabela e conflitos.</summary>
    [HttpPost("{id:guid}/mesclar")]
    [ProducesResponseType(typeof(MesclagemPessoaResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<MesclagemPessoaResponse>> Mesclar(
        Guid id,
        [FromBody] MesclarPessoaRequest request,
        [FromQuery] bool simular,
        CancellationToken cancellationToken)
    {
        var response = simular
            ? await avulsas.SimularMesclagemAsync(id, request.DestinoId, cancellationToken)
            : await avulsas.MesclarAsync(id, request.DestinoId, cancellationToken);
        return response is null ? NotFoundResponse() : Ok(response);
    }

    /// <summary>Avulsas usadas com frequência (3+ contas em 90 dias) que valem promover.</summary>
    [HttpGet("sugestoes-promocao")]
    [ProducesResponseType(typeof(IReadOnlyList<SugestaoPromocaoPessoaResponse>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<SugestaoPromocaoPessoaResponse>>> ListarSugestoesPromocao(CancellationToken cancellationToken) =>
        Ok(await avulsas.ListarSugestoesPromocaoAsync(cancellationToken));

    /// <summary>Dispensa a sugestão de promover: só volta depois de 90 dias e 3 contas a mais.</summary>
    [HttpPost("{id:guid}/sugestao-promocao/dispensar")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> DispensarSugestaoPromocao(Guid id, CancellationToken cancellationToken) =>
        await avulsas.DispensarSugestaoAsync(id, cancellationToken) ? NoContent() : NotFoundResponse();

    /// <summary>Pessoas sem conta em 12 meses, sem recorrência ativa, sem chave Pix e fora da família (para arquivar em lote).</summary>
    [HttpGet("candidatas-arquivamento")]
    [ProducesResponseType(typeof(IReadOnlyList<PessoaInativaCandidataResponse>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<PessoaInativaCandidataResponse>>> ListarCandidatasArquivamento(CancellationToken cancellationToken) =>
        Ok(await avulsas.ListarCandidatasArquivamentoAsync(cancellationToken));

    [HttpGet]
    [ProducesResponseType(typeof(PessoaListResponse), StatusCodes.Status200OK)]
    public async Task<ActionResult<PessoaListResponse>> Listar(
        [FromQuery] PessoaListQueryRequest query,
        CancellationToken cancellationToken)
    {
        return Ok(await service.ListarAsync(query, cancellationToken));
    }

    [HttpGet("{id:guid}")]
    [ProducesResponseType(typeof(PessoaDetalheResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<PessoaDetalheResponse>> ObterPorId(Guid id, CancellationToken cancellationToken)
    {
        var response = await service.ObterPorIdAsync(id, cancellationToken);
        return response is null ? NotFoundResponse() : Ok(response);
    }

    [HttpPost]
    [ProducesResponseType(typeof(PessoaDetalheResponse), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<PessoaDetalheResponse>> Criar(
        [FromBody] CriarPessoaRequest request,
        CancellationToken cancellationToken)
    {
        var response = await service.CriarAsync(request, cancellationToken);
        return CreatedAtAction(nameof(ObterPorId), new { id = response.Id }, response);
    }

    [HttpPut("{id:guid}")]
    [ProducesResponseType(typeof(PessoaDetalheResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<PessoaDetalheResponse>> Atualizar(
        Guid id,
        [FromBody] AtualizarPessoaRequest request,
        CancellationToken cancellationToken)
    {
        var response = await service.AtualizarAsync(id, request, cancellationToken);
        return response is null ? NotFoundResponse() : Ok(response);
    }

    [HttpDelete("{id:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Excluir(Guid id, CancellationToken cancellationToken)
    {
        var excluida = await service.ExcluirAsync(id, cancellationToken);
        return excluida ? NoContent() : NotFoundResponse();
    }

    [HttpPatch("{id:guid}/ativar")]
    [ProducesResponseType(typeof(PessoaDetalheResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<PessoaDetalheResponse>> Ativar(Guid id, CancellationToken cancellationToken)
    {
        var response = await service.DefinirAtivacaoAsync(id, true, cancellationToken);
        return response is null ? NotFoundResponse() : Ok(response);
    }

    [HttpPatch("{id:guid}/inativar")]
    [ProducesResponseType(typeof(PessoaDetalheResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<PessoaDetalheResponse>> Inativar(Guid id, CancellationToken cancellationToken)
    {
        var response = await service.DefinirAtivacaoAsync(id, false, cancellationToken);
        return response is null ? NotFoundResponse() : Ok(response);
    }
    [HttpGet("{id:guid}/resumo-financeiro")]
    [ProducesResponseType(typeof(PessoaResumoFinanceiroResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<PessoaResumoFinanceiroResponse>> ObterResumoFinanceiro(Guid id, CancellationToken cancellationToken)
    {
        var response = await resumoFinanceiroService.ObterResumoAsync(id, cancellationToken);
        return response is null ? NotFoundResponse() : Ok(response);
    }
}
