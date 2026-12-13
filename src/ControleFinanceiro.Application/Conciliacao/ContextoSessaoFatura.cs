using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Domain.Financeiro;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Application.Conciliacao;

/// <summary>
/// Sessão de conciliação e fatura rastreadas, carregadas uma única vez e reaproveitadas entre os
/// itens de um lote (R2-IMP-06). Cada item roda na própria transação
/// (<see cref="ExecutarAsync{T}"/>); quando ela é desfeita o rastreamento é limpo, então o contexto
/// é invalidado e a sessão é recarregada só nesse caso.
/// </summary>
internal sealed class ContextoSessaoFatura(IAppDbContext db, Guid faturaId, Guid sessaoId)
{
    public Guid FaturaId => faturaId;
    public Guid SessaoId => sessaoId;
    public Domain.Conciliacao.Conciliacao? Sessao { get; private set; }
    public FaturaCartao? Fatura { get; private set; }

    /// <summary><c>false</c> quando a sessão não existe nesta fatura (ou não é deste workspace).</summary>
    public async Task<bool> CarregarAsync(CancellationToken ct)
    {
        if (Sessao is not null && Fatura is not null) return true;
        Sessao = await db.Conciliacoes.Include(x => x.Itens).SingleOrDefaultAsync(x => x.Id == sessaoId && x.FaturaId == faturaId, ct);
        if (Sessao is null) return false;
        Fatura = await db.FaturasCartao.SingleAsync(x => x.Id == faturaId, ct);
        return true;
    }

    public void Invalidar()
    {
        Sessao = null;
        Fatura = null;
    }

    /// <summary>
    /// Executa a operação numa transação própria. Nova tentativa da estratégia de execução ou falha
    /// descartam o que estava rastreado, então a sessão é recarregada.
    /// </summary>
    public async Task<T> ExecutarAsync<T>(IAtomicOperation atomic, Func<Task<T>> operacao, CancellationToken ct)
    {
        var tentativas = 0;
        try
        {
            return await atomic.ExecutarAsync(async () =>
            {
                if (tentativas++ > 0) Invalidar();
                return await operacao();
            }, ct);
        }
        catch
        {
            Invalidar();
            throw;
        }
    }
}
