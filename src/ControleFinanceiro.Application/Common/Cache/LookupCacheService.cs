using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Domain.Cadastros.ContasGerenciais;
using ControleFinanceiro.Domain.Cadastros.FormasPagamento;
using ControleFinanceiro.Domain.Financeiro;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace ControleFinanceiro.Application.Common.Cache;

/// <summary>
/// Lookups de catálogo usados pelos serviços financeiros (PERF-05).
/// <list type="bullet">
/// <item>Status de conta e de movimentação são catálogo global e fixo (seed): ficam no <see cref="IMemoryCache"/>
/// do processo e são lidos uma vez, compartilhados entre requisições.</item>
/// <item>Formas de pagamento e contas gerenciais são do workspace e mudam pelos cadastros: são lidas do
/// <see cref="IAppDbContext"/> da própria requisição (sem abrir outro escopo/conexão) e memorizadas só durante a
/// requisição, por workspace. Assim nenhum CRUD precisa invalidar cache entre requisições.</item>
/// </list>
/// </summary>
public sealed class LookupCacheService(IAppDbContext dbContext, IMemoryCache memoryCache) : ILookupCacheService
{
    private const string ChaveStatusConta = "lookup:status-conta";
    private const string ChaveStatusMovimentacao = "lookup:status-movimentacao";
    private static readonly TimeSpan ExpiracaoCatalogo = TimeSpan.FromHours(6);

    private readonly Dictionary<Guid, IReadOnlyList<FormaPagamento>> _formasPorWorkspace = [];
    private readonly Dictionary<Guid, IReadOnlyList<ContaGerencial>> _contasGerenciaisPorWorkspace = [];

    public Task<IReadOnlyList<StatusConta>> GetAllStatusContaAsync(CancellationToken cancellationToken)
        => ObterCatalogoAsync(ChaveStatusConta, dbContext.StatusContas, cancellationToken);

    public async Task<StatusConta?> GetStatusContaByIdAsync(Guid id, CancellationToken cancellationToken)
        => (await GetAllStatusContaAsync(cancellationToken)).FirstOrDefault(x => x.Id == id);

    public Task<IReadOnlyList<StatusMovimentacao>> GetAllStatusMovimentacaoAsync(CancellationToken cancellationToken)
        => ObterCatalogoAsync(ChaveStatusMovimentacao, dbContext.StatusMovimentacoes, cancellationToken);

    public async Task<StatusMovimentacao?> GetStatusMovimentacaoByIdAsync(Guid id, CancellationToken cancellationToken)
        => (await GetAllStatusMovimentacaoAsync(cancellationToken)).FirstOrDefault(x => x.Id == id);

    public Task<IReadOnlyList<FormaPagamento>> GetAllFormaPagamentoAsync(CancellationToken cancellationToken)
        => ObterDoWorkspaceAsync(_formasPorWorkspace, dbContext.FormasPagamento, cancellationToken);

    public async Task<FormaPagamento?> GetFormaPagamentoByIdAsync(Guid id, CancellationToken cancellationToken)
        => (await GetAllFormaPagamentoAsync(cancellationToken)).FirstOrDefault(x => x.Id == id);

    public Task<IReadOnlyList<ContaGerencial>> GetAllContaGerencialAsync(CancellationToken cancellationToken)
        => ObterDoWorkspaceAsync(_contasGerenciaisPorWorkspace, dbContext.ContasGerenciais, cancellationToken);

    public async Task<ContaGerencial?> GetContaGerencialByIdAsync(Guid id, CancellationToken cancellationToken)
        => (await GetAllContaGerencialAsync(cancellationToken)).FirstOrDefault(x => x.Id == id);

    public ValueTask RefreshStatusContaAsync(CancellationToken cancellationToken)
    {
        memoryCache.Remove(ChaveStatusConta);
        return ValueTask.CompletedTask;
    }

    public ValueTask RefreshStatusMovimentacaoAsync(CancellationToken cancellationToken)
    {
        memoryCache.Remove(ChaveStatusMovimentacao);
        return ValueTask.CompletedTask;
    }

    public ValueTask RefreshFormaPagamentoAsync(CancellationToken cancellationToken)
    {
        _formasPorWorkspace.Clear();
        return ValueTask.CompletedTask;
    }

    public ValueTask RefreshContaGerencialAsync(CancellationToken cancellationToken)
    {
        _contasGerenciaisPorWorkspace.Clear();
        return ValueTask.CompletedTask;
    }

    public async ValueTask RefreshAllAsync(CancellationToken cancellationToken)
    {
        await RefreshStatusContaAsync(cancellationToken);
        await RefreshStatusMovimentacaoAsync(cancellationToken);
        await RefreshFormaPagamentoAsync(cancellationToken);
        await RefreshContaGerencialAsync(cancellationToken);
    }

    private async Task<IReadOnlyList<T>> ObterCatalogoAsync<T>(string chave, IQueryable<T> origem, CancellationToken cancellationToken)
        where T : class
    {
        if (memoryCache.TryGetValue(chave, out IReadOnlyList<T>? itens) && itens is not null)
            return itens;

        itens = await origem.AsNoTracking().ToListAsync(cancellationToken);
        return memoryCache.Set(chave, itens, ExpiracaoCatalogo);
    }

    private async Task<IReadOnlyList<T>> ObterDoWorkspaceAsync<T>(
        Dictionary<Guid, IReadOnlyList<T>> memoria,
        IQueryable<T> origem,
        CancellationToken cancellationToken)
        where T : class
    {
        var workspace = dbContext.WorkspaceCorrente ?? Guid.Empty;
        if (memoria.TryGetValue(workspace, out var itens))
            return itens;

        itens = await origem.AsNoTracking().ToListAsync(cancellationToken);
        memoria[workspace] = itens;
        return itens;
    }
}
