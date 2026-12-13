using ControleFinanceiro.Application.Common.Extensions;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.FinanceAI.Agente.Referencias;
using ControleFinanceiro.Domain.Financeiro;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Application.FinanceAI.Agente.Operacoes;

public sealed record SugestaoLancamento(
    Guid? ContaGerencialId,
    Guid? FormaPagamentoId,
    Guid? CartaoId,
    Guid? PagadorId,
    Guid? RecebedorId,
    Guid? ContaBancariaId,
    int Ocorrencias)
{
    public static readonly SugestaoLancamento Vazia = new(null, null, null, null, null, null, 0);
}

public interface ISugestaoLancamentoService
{
    /// <summary>Padrões dos lançamentos anteriores do mesmo fornecedor (ou da mesma descrição).</summary>
    Task<SugestaoLancamento> SugerirDespesaAsync(Guid? recebedorId, string? descricao, CancellationToken cancellationToken);

    /// <summary>Padrões dos recebimentos anteriores do mesmo pagador (ou da mesma descrição).</summary>
    Task<SugestaoLancamento> SugerirReceitaAsync(Guid? pagadorId, string? descricao, CancellationToken cancellationToken);

    /// <summary>Conta bancária com mais movimentações recentes.</summary>
    Task<Guid?> ContaBancariaMaisUsadaAsync(CancellationToken cancellationToken);
}

/// <summary>
/// "Memória" do agente: aprende com o que a família já lançou, para que a LLM
/// não precise perguntar categoria/forma de pagamento/cartão toda vez.
/// </summary>
public sealed class SugestaoLancamentoService(IAppDbContext db) : ISugestaoLancamentoService
{
    private const int JanelaHistorico = 40;

    public async Task<SugestaoLancamento> SugerirDespesaAsync(Guid? recebedorId, string? descricao, CancellationToken cancellationToken)
    {
        var consulta = db.ContasPagar.AsNoTracking().Where(c => c.StatusContaId != StatusConta.CanceladaId);

        if (recebedorId.HasValue)
            consulta = consulta.Where(c => c.RecebedorId == recebedorId.Value);
        else if (TermoBusca(descricao) is { } termo)
            consulta = consulta.Where(c => EF.Functions.Like(c.Descricao.ToLower(), $"%{PadraoLike.Escapar(termo)}%", PadraoLike.Escape));
        else
            return SugestaoLancamento.Vazia;

        var linhas = await consulta
            .OrderByDescending(c => c.DataEmissao)
            .Take(JanelaHistorico)
            .Select(c => new LinhaHistorico(c.Id, c.FormaPagamentoId, c.CartaoId, c.PagadorId, c.RecebedorId, c.ContaBancariaId))
            .ToListAsync(cancellationToken);

        if (linhas.Count == 0 && recebedorId.HasValue && TermoBusca(descricao) is not null)
            return await SugerirDespesaAsync(null, descricao, cancellationToken);

        var ids = linhas.Select(l => l.Id).ToList();
        var categorias = await db.RateiosContaGerencial.AsNoTracking()
            .Where(r => r.ContaPagarId.HasValue && ids.Contains(r.ContaPagarId.Value))
            .Select(r => new { Conta = r.ContaPagarId!.Value, r.ContaGerencialId, r.Valor })
            .ToListAsync(cancellationToken);

        return Consolidar(linhas, categorias
            .GroupBy(c => c.Conta)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.Valor).First().ContaGerencialId));
    }

    public async Task<SugestaoLancamento> SugerirReceitaAsync(Guid? pagadorId, string? descricao, CancellationToken cancellationToken)
    {
        var consulta = db.ContasReceber.AsNoTracking().Where(c => c.StatusContaId != StatusConta.CanceladaId);

        if (pagadorId.HasValue)
            consulta = consulta.Where(c => c.PagadorId == pagadorId.Value);
        else if (TermoBusca(descricao) is { } termo)
            consulta = consulta.Where(c => EF.Functions.Like(c.Descricao.ToLower(), $"%{PadraoLike.Escapar(termo)}%", PadraoLike.Escape));
        else
            return SugestaoLancamento.Vazia;

        var linhas = await consulta
            .OrderByDescending(c => c.DataEmissao)
            .Take(JanelaHistorico)
            .Select(c => new LinhaHistorico(c.Id, c.FormaPagamentoId, c.CartaoId, c.PagadorId, c.RecebedorId, c.ContaBancariaId))
            .ToListAsync(cancellationToken);

        if (linhas.Count == 0 && pagadorId.HasValue && TermoBusca(descricao) is not null)
            return await SugerirReceitaAsync(null, descricao, cancellationToken);

        var ids = linhas.Select(l => l.Id).ToList();
        var categorias = await db.RateiosContaGerencial.AsNoTracking()
            .Where(r => r.ContaReceberId.HasValue && ids.Contains(r.ContaReceberId.Value))
            .Select(r => new { Conta = r.ContaReceberId!.Value, r.ContaGerencialId, r.Valor })
            .ToListAsync(cancellationToken);

        return Consolidar(linhas, categorias
            .GroupBy(c => c.Conta)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.Valor).First().ContaGerencialId));
    }

    public async Task<Guid?> ContaBancariaMaisUsadaAsync(CancellationToken cancellationToken)
    {
        var mais = await db.MovimentacoesFinanceiras.AsNoTracking()
            .Where(m => m.ContaBancariaId.HasValue)
            .OrderByDescending(m => m.DataMovimentacao)
            .Take(200)
            .Select(m => m.ContaBancariaId!.Value)
            .ToListAsync(cancellationToken);

        return mais.Count == 0
            ? null
            : mais.GroupBy(id => id).OrderByDescending(g => g.Count()).First().Key;
    }

    /// <summary>Primeira palavra significativa da descrição, normalizada para o LIKE.</summary>
    public static string? TermoBusca(string? descricao)
    {
        var normalizado = CorrespondenciaTexto.Normalizar(descricao);
        return normalizado
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault(t => t.Length >= 3 && !t.All(char.IsDigit));
    }

    private static SugestaoLancamento Consolidar(IReadOnlyList<LinhaHistorico> linhas, IReadOnlyDictionary<Guid, Guid> categoriaPorConta)
    {
        if (linhas.Count == 0)
            return SugestaoLancamento.Vazia;

        return new SugestaoLancamento(
            Moda(linhas.Select(l => categoriaPorConta.TryGetValue(l.Id, out var c) ? c : (Guid?)null)),
            Moda(linhas.Select(l => (Guid?)l.FormaPagamentoId)),
            Moda(linhas.Select(l => l.CartaoId)),
            Moda(linhas.Select(l => l.PagadorId)),
            Moda(linhas.Select(l => l.RecebedorId)),
            Moda(linhas.Select(l => l.ContaBancariaId)),
            linhas.Count);
    }

    // Mais frequente; em empate vence o mais recente (as linhas vêm do mais recente para o mais antigo).
    private static Guid? Moda(IEnumerable<Guid?> valores) =>
        valores
            .Select((v, ordem) => (v, ordem))
            .Where(x => x.v.HasValue)
            .GroupBy(x => x.v!.Value)
            .OrderByDescending(g => g.Count())
            .ThenBy(g => g.Min(x => x.ordem))
            .Select(g => (Guid?)g.Key)
            .FirstOrDefault();

    private sealed record LinhaHistorico(
        Guid Id,
        Guid FormaPagamentoId,
        Guid? CartaoId,
        Guid? PagadorId,
        Guid? RecebedorId,
        Guid? ContaBancariaId);
}
