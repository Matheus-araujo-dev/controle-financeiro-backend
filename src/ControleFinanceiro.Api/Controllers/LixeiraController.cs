using ControleFinanceiro.Application.Common.Lixeira;
using ControleFinanceiro.Application.Common.Lote;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Api.Filters;
using ControleFinanceiro.Contracts.Errors;
using ControleFinanceiro.Contracts.Lote;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ControleFinanceiro.Api.Controllers;

/// <summary>Lixeira: itens excluídos nos últimos 30 dias, com restauração individual ou em lote.</summary>
[ApiController]
[Authorize]
[Route("api/v1/lixeira")]
public sealed class LixeiraController(LixeiraAppService lixeira, LoteAppService lote) : ApiControllerBase
{
    [HttpGet]
    [ProducesResponseType(typeof(LixeiraListResponse), StatusCodes.Status200OK)]
    public Task<LixeiraListResponse> Listar(
        [FromQuery] string? tipo, [FromQuery] int pagina = 1, [FromQuery] int tamanhoPagina = 50, CancellationToken ct = default) =>
        lixeira.ListarAsync(string.IsNullOrWhiteSpace(tipo) ? null : tipo, pagina, tamanhoPagina, ct);

    [HttpPost("restaurar")]
    [ProducesResponseType(typeof(LoteResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status400BadRequest)]
    public Task<LoteResponse> Restaurar([FromBody] RestaurarLixeiraRequest request, [FromQuery] bool simular, CancellationToken ct) =>
        lote.RestaurarAsync(request, simular, ct);
}

/// <summary>Desfazer: reverte uma operação de escrita recente inteira (id do cabeçalho X-Operacao-Id ou do lote).</summary>
[ApiController]
[Authorize]
[Route("api/v1/operacoes")]
public sealed class OperacoesController(IDesfazerOperacao desfazer) : ApiControllerBase
{
    [HttpPost("{id:guid}/desfazer")]
    [SemOperacaoDesfazivel]
    [ProducesResponseType(typeof(DesfazerOperacaoResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status404NotFound)]
    public async Task<DesfazerOperacaoResponse> Desfazer(Guid id, CancellationToken ct)
    {
        var resultado = await desfazer.DesfazerAsync(id, ct);
        return new DesfazerOperacaoResponse(resultado.OperacaoId, resultado.Revertidos, resultado.Mensagem);
    }
}
