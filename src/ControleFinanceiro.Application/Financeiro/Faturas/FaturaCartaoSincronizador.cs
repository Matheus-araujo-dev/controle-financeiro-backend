using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Domain.Cadastros.Cartoes;
using ControleFinanceiro.Domain.Financeiro;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Application.Financeiro.Faturas;

/// <summary>
/// Estado de uma compra de cartão alterada na unidade de trabalho corrente (ainda não gravada).
/// <see cref="CartaoIdAnterior"/>/<see cref="DataVencimentoAnterior"/> são os valores do banco, para
/// que a fatura de onde a compra saiu também seja recalculada.
/// </summary>
public sealed record CompraCartaoAlterada(
    Guid Id,
    Guid? CartaoId,
    Guid StatusContaId,
    DateOnly DataVencimento,
    decimal ValorLiquido,
    bool Removida,
    Guid? CartaoIdAnterior,
    DateOnly? DataVencimentoAnterior);

/// <summary>O que precisa ser sincronizado: compras alteradas, cartões inteiros ou tudo.</summary>
public sealed record EscopoSincronizacaoFaturas(
    IReadOnlyCollection<CompraCartaoAlterada> Compras,
    IReadOnlyCollection<Guid> CartoesCompletos,
    IReadOnlyCollection<FaturaCartao> FaturasNovas,
    bool Todos = false)
{
    public static EscopoSincronizacaoFaturas Completo { get; } = new([], [], [], Todos: true);
}

/// <summary>
/// Mantém <see cref="FaturaCartao"/> coerente com as compras do cartão (PERF-01/INT-15). Chamado na
/// gravação (antes do <c>SaveChanges</c>) com as compras alteradas, recalcula só as competências
/// afetadas; as leituras de fatura não sincronizam nem gravam. Itens de uma fatura: compras do
/// cartão não canceladas cuja competência, pelo vencimento, é a da fatura
/// (<see cref="FaturaCartaoCompetencia.CalcularPorDataVencimento"/>); total: <see cref="FaturaCartao.CalcularTotal"/>.
/// </summary>
public static class FaturaCartaoSincronizador
{
    public static async Task SincronizarAsync(
        IAppDbContext db,
        EscopoSincronizacaoFaturas escopo,
        DateOnly hoje,
        CancellationToken cancellationToken)
    {
        var cartoes = await CarregarCartoesAsync(db, escopo, cancellationToken);
        if (cartoes.Count == 0)
        {
            return;
        }

        var completos = escopo.Todos
            ? cartoes.Keys.ToHashSet()
            : escopo.CartoesCompletos.Where(cartoes.ContainsKey).ToHashSet();

        // Meses de vencimento afetados por cartão (a competência é função só do mês do vencimento).
        var mesesAfetados = new Dictionary<Guid, HashSet<DateOnly>>();
        foreach (var compra in escopo.Compras)
        {
            AdicionarMes(compra.CartaoId, compra.DataVencimento);
            if (compra.DataVencimentoAnterior.HasValue)
            {
                AdicionarMes(compra.CartaoIdAnterior, compra.DataVencimentoAnterior.Value);
            }
        }

        var itens = new Dictionary<Guid, ItemFatura>();
        foreach (var cartaoId in completos)
        {
            foreach (var item in await CarregarItensAsync(db, cartaoId, null, null, cancellationToken))
            {
                itens[item.Id] = item;
            }
        }

        foreach (var (cartaoId, meses) in mesesAfetados)
        {
            var inicio = meses.Min();
            var fim = meses.Max().AddMonths(1).AddDays(-1);
            foreach (var item in await CarregarItensAsync(db, cartaoId, inicio, fim, cancellationToken))
            {
                itens[item.Id] = item;
            }
        }

        // Sobrepõe o estado ainda não gravado das compras alteradas.
        foreach (var compra in escopo.Compras)
        {
            itens.Remove(compra.Id);
            if (!compra.Removida && compra.CartaoId.HasValue && cartoes.ContainsKey(compra.CartaoId.Value) &&
                compra.StatusContaId != StatusConta.CanceladaId)
            {
                itens[compra.Id] = new ItemFatura(compra.Id, compra.CartaoId.Value, compra.DataVencimento, compra.ValorLiquido);
            }
        }

        var chavesAfetadas = new HashSet<(Guid CartaoId, string Competencia)>();
        foreach (var (cartaoId, meses) in mesesAfetados)
        {
            foreach (var mes in meses)
            {
                chavesAfetadas.Add((cartaoId, Competencia(cartoes[cartaoId], mes).Competencia));
            }
        }

        var grupos = itens.Values
            .Select(item => (Item: item, Calculo: Competencia(cartoes[item.CartaoId], item.DataVencimento)))
            .GroupBy(x => (x.Item.CartaoId, x.Calculo.Competencia))
            .Where(g => completos.Contains(g.Key.CartaoId) || chavesAfetadas.Contains(g.Key))
            .ToDictionary(
                g => g.Key,
                g => g.OrderBy(x => x.Item.DataVencimento).ThenBy(x => x.Item.Id).ToArray());

        var cartaoIds = cartoes.Keys.ToArray();
        var faturas = (await db.FaturasCartao
                .Where(x => cartaoIds.Contains(x.CartaoId))
                .ToListAsync(cancellationToken))
            .Concat(escopo.FaturasNovas.Where(x => cartoes.ContainsKey(x.CartaoId)))
            .GroupBy(x => (x.CartaoId, x.Competencia))
            .ToDictionary(g => g.Key, g => g.First());

        var recalculadas = new List<FaturaCartao>();
        foreach (var (chave, grupo) in grupos)
        {
            var valores = grupo.Select(x => x.Item.ValorLiquido).ToArray();
            var primeiro = grupo[0].Calculo;
            if (faturas.TryGetValue(chave, out var existente))
            {
                recalculadas.Add(existente);
                // Fatura já fechada: alteração nos dias do cartão não re-data competências passadas.
                if (existente.EstaFechada(hoje))
                {
                    existente.RecalcularTotal(valores);
                }
                else
                {
                    existente.AtualizarDadosGerados(primeiro.DataFechamento, primeiro.DataVencimento, valores);
                }

                continue;
            }

            db.FaturasCartao.Add(FaturaCartao.Criar(
                chave.CartaoId,
                chave.Competencia,
                primeiro.DataFechamento,
                primeiro.DataVencimento,
                FaturaCartao.CalcularTotal(valores),
                null));
        }

        var semItens = faturas
            .Where(x => (completos.Contains(x.Key.CartaoId) || chavesAfetadas.Contains(x.Key)) && !grupos.ContainsKey(x.Key))
            .Select(x => x.Value)
            .ToArray();
        var referenciadas = await CarregarFaturasReferenciadasAsync(db, semItens, escopo, cancellationToken);
        foreach (var fatura in semItens)
        {
            if (fatura.Status == StatusFaturaCartao.Aberta && !referenciadas.Contains(fatura.Id))
            {
                // Fatura aberta sem nenhuma compra restante não representa obrigação real.
                db.FaturasCartao.Remove(fatura);
            }
            else
            {
                fatura.RecalcularTotal([]);
            }
        }

        await AtualizarContasDasFaturasFechadasAsync(db, recalculadas, cancellationToken);

        void AdicionarMes(Guid? cartaoId, DateOnly vencimento)
        {
            if (!cartaoId.HasValue || !cartoes.ContainsKey(cartaoId.Value) || completos.Contains(cartaoId.Value))
            {
                return;
            }

            if (!mesesAfetados.TryGetValue(cartaoId.Value, out var meses))
            {
                meses = [];
                mesesAfetados[cartaoId.Value] = meses;
            }

            meses.Add(new DateOnly(vencimento.Year, vencimento.Month, 1));
        }
    }

    /// <summary>
    /// INT-28: a conta a pagar gerada no fechamento nasce com o total do momento; compras lançadas,
    /// editadas ou estornadas depois mudam o total da fatura fechada e a conta (ainda não paga)
    /// acompanha, para que fatura e conta não fiquem com valores diferentes. O mesmo vale quando uma
    /// importação informa o total do documento (<see cref="FaturaCartao.InformarValorDocumento"/>).
    /// </summary>
    internal static async Task AtualizarContasDasFaturasFechadasAsync(
        IAppDbContext db,
        IReadOnlyCollection<FaturaCartao> recalculadas,
        CancellationToken cancellationToken)
    {
        var fechadas = recalculadas
            .Where(x => x.Status == StatusFaturaCartao.Fechada && x.ValorTotal > 0)
            .GroupBy(x => x.Id)
            .ToDictionary(g => g.Key, g => g.First());
        if (fechadas.Count == 0)
        {
            return;
        }

        var ids = fechadas.Keys.ToArray();
        var contas = await db.ContasPagar
            .Where(x => x.FaturaCartaoId.HasValue && ids.Contains(x.FaturaCartaoId.Value) && x.CartaoId == null &&
                        x.StatusContaId != StatusConta.LiquidadaId &&
                        x.StatusContaId != StatusConta.ParcialId &&
                        x.StatusContaId != StatusConta.CanceladaId)
            .ToListAsync(cancellationToken);

        foreach (var conta in contas)
        {
            var total = fechadas[conta.FaturaCartaoId!.Value].ValorTotal;
            if (conta.ValorLiquido != total)
            {
                conta.AtualizarValorDaFatura(total);
            }
        }
    }

    /// <summary>
    /// Faturas que não podem ser excluídas por terem histórico ligado a elas (conta consolidada ou
    /// vinculada, pagamento, conciliação). Contas excluídas nesta mesma gravação não contam.
    /// </summary>
    private static async Task<HashSet<Guid>> CarregarFaturasReferenciadasAsync(
        IAppDbContext db,
        IReadOnlyCollection<FaturaCartao> faturas,
        EscopoSincronizacaoFaturas escopo,
        CancellationToken cancellationToken)
    {
        var ids = faturas.Where(x => x.Status == StatusFaturaCartao.Aberta).Select(x => x.Id).ToArray();
        if (ids.Length == 0)
        {
            return [];
        }

        var removidas = escopo.Compras.Where(x => x.Removida).Select(x => x.Id).ToArray();
        var porConta = await db.ContasPagar.AsNoTracking()
            .Where(x => x.FaturaCartaoId.HasValue && ids.Contains(x.FaturaCartaoId.Value) && !removidas.Contains(x.Id))
            .Select(x => x.FaturaCartaoId!.Value)
            .ToListAsync(cancellationToken);
        var porMovimentacao = await db.MovimentacoesFinanceiras.AsNoTracking()
            .Where(x => x.FaturaCartaoId.HasValue && ids.Contains(x.FaturaCartaoId.Value))
            .Select(x => x.FaturaCartaoId!.Value)
            .ToListAsync(cancellationToken);
        var porConciliacao = await db.Conciliacoes.AsNoTracking()
            .Where(x => x.FaturaId.HasValue && ids.Contains(x.FaturaId.Value))
            .Select(x => x.FaturaId!.Value)
            .ToListAsync(cancellationToken);

        return porConta.Concat(porMovimentacao).Concat(porConciliacao).ToHashSet();
    }

    private static async Task<Dictionary<Guid, Cartao>> CarregarCartoesAsync(
        IAppDbContext db,
        EscopoSincronizacaoFaturas escopo,
        CancellationToken cancellationToken)
    {
        // Consulta rastreada: um cartão alterado na mesma unidade de trabalho vem com os dias novos.
        if (escopo.Todos)
        {
            return await db.Cartoes.ToDictionaryAsync(x => x.Id, cancellationToken);
        }

        var ids = escopo.Compras
            .SelectMany(x => new[] { x.CartaoId, x.CartaoIdAnterior })
            .Where(x => x.HasValue)
            .Select(x => x!.Value)
            .Concat(escopo.CartoesCompletos)
            .Distinct()
            .ToArray();

        if (ids.Length == 0)
        {
            return [];
        }

        return await db.Cartoes.Where(x => ids.Contains(x.Id)).ToDictionaryAsync(x => x.Id, cancellationToken);
    }

    private static Task<List<ItemFatura>> CarregarItensAsync(
        IAppDbContext db,
        Guid cartaoId,
        DateOnly? vencimentoInicial,
        DateOnly? vencimentoFinal,
        CancellationToken cancellationToken)
    {
        var consulta = db.ContasPagar.AsNoTracking()
            .Where(x => x.CartaoId == cartaoId && x.StatusContaId != StatusConta.CanceladaId);

        if (vencimentoInicial.HasValue)
        {
            consulta = consulta.Where(x => x.DataVencimento >= vencimentoInicial.Value);
        }

        if (vencimentoFinal.HasValue)
        {
            consulta = consulta.Where(x => x.DataVencimento <= vencimentoFinal.Value);
        }

        return consulta
            .Select(x => new ItemFatura(x.Id, x.CartaoId!.Value, x.DataVencimento, x.ValorLiquido))
            .ToListAsync(cancellationToken);
    }

    private static FaturaCartaoCompetencia.Resultado Competencia(Cartao cartao, DateOnly dataVencimento) =>
        FaturaCartaoCompetencia.CalcularPorDataVencimento(dataVencimento, cartao.DiaFechamentoFatura, cartao.DiaVencimentoFatura);

    private sealed record ItemFatura(Guid Id, Guid CartaoId, DateOnly DataVencimento, decimal ValorLiquido);
}
