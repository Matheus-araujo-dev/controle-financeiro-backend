using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.Financeiro.Faturas;
using ControleFinanceiro.Domain.Financeiro;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Application.FinanceAI;

/// <summary>
/// Metas de orçamento do mês que atingiram o limiar de alerta (CC-05): uma consulta só para os
/// alertas de WhatsApp, e-mail e push. O realizado vem dos rateios gerenciais das contas a pagar não
/// canceladas com vencimento no mês, sem a conta consolidada da fatura (a compra de cartão já conta
/// pelos itens — mesma regra das telas, <see cref="DespesaCartao"/>).
/// </summary>
internal static class MetasOrcamentoEmAlerta
{
    public const decimal Limiar = 0.90m;

    internal sealed record MetaEmAlerta(Guid ContaGerencialId, string CategoriaNome, decimal ValorMeta, decimal Realizado, decimal Percentual)
    {
        public bool Estourada => Percentual >= 1m;

        /// <summary>
        /// Chave de deduplicação do aviso (LOG-16): categoria, competência e faixa (90% ou 100%), sem a
        /// data — o mesmo aviso não se repete nos dias seguintes; passar de 100% é um aviso novo.
        /// </summary>
        public string ChaveAviso(string competencia) => $"{ContaGerencialId}:{competencia}:{(Estourada ? "100" : "90")}";
    }

    public static async Task<IReadOnlyList<MetaEmAlerta>> ConsultarAsync(
        IAppDbContext db, Guid familiaId, DateOnly hoje, CancellationToken cancellationToken)
    {
        var competencia = hoje.ToString("yyyy-MM");
        var inicioMes = new DateOnly(hoje.Year, hoje.Month, 1);
        var fimMes = inicioMes.AddMonths(1).AddDays(-1);

        var metas = await (
            from m in db.MetasOrcamento
            join cg in db.ContasGerenciais on m.ContaGerencialId equals cg.Id
            where m.FamiliaId == familiaId && m.Competencia == competencia
            select new { m.ContaGerencialId, m.ValorMeta, CategoriaNome = cg.Descricao })
            .AsNoTracking()
            .ToListAsync(cancellationToken);

        if (metas.Count == 0)
            return [];

        var realizadoPorCategoria = await (
            from r in db.RateiosContaGerencial
            join cp in db.ContasPagar.SemContaConsolidadaDeFatura() on r.ContaPagarId equals cp.Id
            where r.FamiliaId == familiaId
               && r.ContaPagarId.HasValue
               && cp.StatusContaId != StatusConta.CanceladaId
               && cp.DataVencimento >= inicioMes
               && cp.DataVencimento <= fimMes
            group r.Valor by r.ContaGerencialId into g
            select new { ContaGerencialId = g.Key, Total = g.Sum() })
            .AsNoTracking()
            .ToDictionaryAsync(x => x.ContaGerencialId, x => x.Total, cancellationToken);

        return metas
            .Select(meta =>
            {
                var realizado = realizadoPorCategoria.GetValueOrDefault(meta.ContaGerencialId);
                var percentual = meta.ValorMeta > 0 ? realizado / meta.ValorMeta : 0m;
                return new MetaEmAlerta(meta.ContaGerencialId, meta.CategoriaNome, meta.ValorMeta, realizado, percentual);
            })
            .Where(meta => meta.Percentual >= Limiar)
            .ToList();
    }
}
