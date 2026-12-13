using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.Financeiro.Common;
using ControleFinanceiro.Contracts.Common;
using ControleFinanceiro.Contracts.Financeiro.Common;
using ControleFinanceiro.Contracts.Financeiro.ContasPagar;

namespace ControleFinanceiro.Application.Financeiro.ContasPagar;

public sealed class ContaPagarAppService(
    IContaPagarQueryService queryService,
    IContaPagarCommandService commandService,
    IContaVinculadaCommandService contaVinculada) : IContaPagarAppService
{
    private readonly IContaPagarQueryService _queryService = queryService;
    private readonly IContaPagarCommandService _commandService = commandService;

    public Task<ContaPagarListResponse> ListarAsync(
        ContaPagarListQueryRequest query,
        CancellationToken cancellationToken)
        => _queryService.ListarAsync(query, cancellationToken);

    public Task<CursorPagedResult<ContaPagarResumoResponse>> ListarCursorAsync(
        ContaPagarCursorQueryRequest query,
        CancellationToken cancellationToken)
        => _queryService.ListarCursorAsync(query, cancellationToken);

    public Task<ContaPagarDetalheResponse?> ObterPorIdAsync(Guid id, CancellationToken cancellationToken)
        => _queryService.ObterPorIdAsync(id, cancellationToken);

    public Task<ContaPagarDetalheResponse> CriarAsync(CriarContaPagarRequest request, CancellationToken cancellationToken)
        => _commandService.CriarAsync(request, cancellationToken);

    public Task<ContaPagarDetalheResponse> CriarAsync(CriarContaPagarRequest request, string? chaveIdempotencia, CancellationToken cancellationToken)
        => _commandService.CriarAsync(request, chaveIdempotencia, cancellationToken);

    public Task<ContaPagarDetalheResponse?> AtualizarAsync(Guid id, AtualizarContaPagarRequest request, CancellationToken cancellationToken)
        => request.PropagarParaVinculada
            ? contaVinculada.AtualizarContaPagarAsync(id, request, cancellationToken)
            : _commandService.AtualizarAsync(id, request, cancellationToken);

    public Task<ContaPagarDetalheResponse?> AlterarFuturasAsync(Guid id, AtualizarContaPagarRequest request, CancellationToken cancellationToken)
        => _commandService.AlterarFuturasAsync(id, request, cancellationToken);

    public Task<ContaPagarDetalheResponse?> GerarOcorrenciasAsync(Guid id, GerarOcorrenciasRecorrenciaRequest request, CancellationToken cancellationToken)
        => _commandService.GerarOcorrenciasAsync(id, request, cancellationToken);

    public Task<ContaPagarDetalheResponse?> PausarRecorrenciaAsync(Guid id, CancellationToken cancellationToken)
        => _commandService.PausarRecorrenciaAsync(id, cancellationToken);

    public Task<ContaPagarDetalheResponse?> EncerrarRecorrenciaAsync(Guid id, EncerrarRecorrenciaRequest request, CancellationToken cancellationToken)
        => _commandService.EncerrarRecorrenciaAsync(id, request, cancellationToken);

    public Task<ContaPagarDetalheResponse?> LiquidarAsync(Guid id, LiquidarContaPagarRequest request, CancellationToken cancellationToken)
        => _commandService.LiquidarAsync(id, request, cancellationToken);

    public Task<ContaPagarDetalheResponse?> EstornarAsync(Guid id, CancellationToken cancellationToken)
        => _commandService.EstornarAsync(id, cancellationToken);

    public Task<ContaPagarDetalheResponse?> CancelarAsync(Guid id, CancelarContaPagarRequest? request, CancellationToken cancellationToken)
        => request?.CancelarContaVinculada == true
            ? contaVinculada.CancelarContaPagarAsync(id, request, cancellationToken)
            : _commandService.CancelarAsync(id, request, cancellationToken);

    public Task<bool> RemoverDaFaturaAsync(Guid id, CancellationToken cancellationToken)
        => _commandService.RemoverDaFaturaAsync(id, cancellationToken);

    public Task<IReadOnlyList<HistoricoEntradaResponse>> ObterHistoricoAsync(Guid id, CancellationToken cancellationToken)
        => _queryService.ObterHistoricoAsync(id, cancellationToken);
}