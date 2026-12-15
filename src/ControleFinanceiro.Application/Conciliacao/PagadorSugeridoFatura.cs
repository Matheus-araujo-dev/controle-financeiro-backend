using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Contracts.Conciliacao;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Application.Conciliacao;

/// <summary>
/// Pagador que a revisão da fatura traz preenchido em cada item, na mesma ordem para a tela e para o
/// agente: pagador gravado na memória do estabelecimento; membro padrão da conta gerencial do item (a
/// da memória, a sugerida ou a escolhida — com rateio, só quando todas as partes têm o mesmo membro);
/// pagador sugerido pela IA; pagador padrão do cartão; único pagador ativo da família.
/// </summary>
public static class PagadorSugeridoFatura
{
    /// <summary>Origens possíveis do pagador preenchido (campo <c>origemPagador</c> do item).</summary>
    public static class Origem
    {
        public const string Memoria = "memoria";
        public const string ContaGerencial = "contaGerencial";
        public const string Sugestao = "sugestao";
        public const string Padrao = "padrao";
    }

    /// <summary>
    /// Membro padrão de cada conta gerencial informada, só quando ele é um pagador ativo (um membro
    /// inativo não pode ser o pagador de uma conta nova).
    /// </summary>
    public static async Task<IReadOnlyDictionary<Guid, Guid>> CarregarMembrosPadraoAsync(
        IAppDbContext db, IEnumerable<Guid> contaGerencialIds, CancellationToken ct)
    {
        var ids = contaGerencialIds.Distinct().ToArray();
        if (ids.Length == 0) return new Dictionary<Guid, Guid>();
        var membros = await (from c in db.ContasGerenciais.AsNoTracking()
                             join p in db.Pessoas.AsNoTracking() on c.MembroPadraoId equals p.Id
                             where ids.Contains(c.Id) && p.Ativo && p.EhPagador
                             select new { c.Id, MembroId = p.Id }).ToListAsync(ct);
        return membros.ToDictionary(x => x.Id, x => x.MembroId);
    }

    /// <summary>
    /// Membro padrão comum às contas gerenciais do item: com uma conta, o dela; com rateio, só quando todas
    /// as partes têm o mesmo membro padrão. Sem conta, ou com membros diferentes, <c>null</c>.
    /// </summary>
    public static Guid? MembroComum(IReadOnlyCollection<Guid> contaGerencialIds, IReadOnlyDictionary<Guid, Guid> membros)
    {
        if (contaGerencialIds.Count == 0) return null;
        Guid? comum = null;
        foreach (var id in contaGerencialIds)
        {
            if (!membros.TryGetValue(id, out var membro)) return null;
            if (comum.HasValue && comum.Value != membro) return null;
            comum = membro;
        }

        return comum;
    }

    /// <summary>Contas gerenciais conhecidas do item: as da memória (rateio) ou, sem ela, a sugerida.</summary>
    public static IReadOnlyCollection<Guid> ContasDoItem(PreferenciasFaturaResponse? preferencias, SugestaoItemConciliacaoResponse? sugestao)
    {
        if (preferencias?.Rateios is { Count: > 0 } rateios) return rateios.Select(x => x.ContaGerencialId).Distinct().ToArray();
        return sugestao?.ContaGerencialId is { } conta ? [conta] : [];
    }

    /// <summary>Aplica a ordem de prioridade e devolve o pagador com a origem dele.</summary>
    public static (Guid? PagadorId, string? Origem) Resolver(Guid? pagadorMemoria, Guid? membroDaConta, Guid? pagadorSugerido, Guid? pagadorPadrao)
    {
        if (pagadorMemoria.HasValue) return (pagadorMemoria, Origem.Memoria);
        if (membroDaConta.HasValue) return (membroDaConta, Origem.ContaGerencial);
        if (pagadorSugerido.HasValue) return (pagadorSugerido, Origem.Sugestao);
        return pagadorPadrao.HasValue ? (pagadorPadrao, Origem.Padrao) : (null, null);
    }
}
