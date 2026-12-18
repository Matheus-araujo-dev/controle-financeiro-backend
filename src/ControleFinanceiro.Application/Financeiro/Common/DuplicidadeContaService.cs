using ControleFinanceiro.Application.Common.Exceptions;
using ControleFinanceiro.Application.Common.Extensions;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Contracts.Financeiro.Common;
using ControleFinanceiro.Contracts.Financeiro.ContasPagar;
using ControleFinanceiro.Contracts.Financeiro.ContasReceber;
using ControleFinanceiro.Application.Financeiro.Participantes;
using ControleFinanceiro.Domain.Financeiro;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Application.Financeiro.Common;

/// <summary>
/// Aviso de possível conta duplicada, uma regra só para a tela/API, o lote e o MCP (que montam o
/// mesmo request de criação): conta em aberto (pendente, vencida, futura ou parcial) com descrição
/// contendo a informada, mesmo vencimento, mesma pessoa (recebedor na conta a pagar, pagador na
/// conta a receber) e o mesmo valor que <b>ficaria gravado</b> — o da 1ª parcela, e em "uma conta
/// por pessoa" o de cada pessoa — com tolerância de centavos.
/// <list type="bullet">
/// <item>Mesmo tipo de lançamento: compara com contas da mesma quantidade de parcelas; um lançamento
/// avulso (sem parcelas e sem recorrência) não é comparado com parcela nem com mês de recorrência.</item>
/// <item>Compra no cartão fica fora do aviso, como a tela sempre fez (a compra entra "em fatura", e o
/// aviso da tela só olhava contas pendentes, vencidas, futuras e parciais pelo vencimento).</item>
/// </list>
/// Parcelas e ocorrências geradas pelo próprio sistema não passam por aqui.
/// </summary>
public sealed class DuplicidadeContaService(IAppDbContext dbContext)
{
    public const int MaximoItens = 5;
    private const decimal Tolerancia = 0.01m;
    private const decimal ToleranciaDividido = 0.02m;

    private static readonly Guid[] StatusEmAberto =
        [StatusConta.PendenteId, StatusConta.VencidaId, StatusConta.FuturoId, StatusConta.ParcialId];

    private sealed record Criterio(
        string? Descricao, DateOnly Vencimento, Guid FormaPagamentoId, decimal[] Valores, decimal Tolerancia,
        int Parcelas, bool Avulso);

    public Task<IReadOnlyList<ContaDuplicadaResponse>> BuscarPagarAsync(CriarContaPagarRequest r, CancellationToken cancellationToken)
    {
        var pessoas = ParticipantesContaHelper.Normalizar(r.PagadoresAdicionaisIds);
        var criterio = Montar(r.Descricao, r.DataVencimento, r.FormaPagamentoId, r.ValorOriginal, r.ValorDesconto, r.ValorJuros,
            r.ValorMulta, r.QuantidadeParcelas, r.Recorrencia is not null, pessoas.Length, r.ValoresPorPagador,
            ParticipantesContaHelper.EhContaUnica(r.ModoDivisao, pessoas.Length));
        return BuscarPagarAsync(criterio, r.RecebedorId, cancellationToken);
    }

    public Task<IReadOnlyList<ContaDuplicadaResponse>> BuscarReceberAsync(CriarContaReceberRequest r, CancellationToken cancellationToken)
    {
        var pessoas = ParticipantesContaHelper.Normalizar(r.PagadoresAdicionaisIds);
        var contaUnica = ParticipantesContaHelper.EhContaUnica(r.ModoDivisao, pessoas.Length);
        var criterio = Montar(r.Descricao, r.DataVencimento, r.FormaPagamentoId, r.ValorOriginal, r.ValorDesconto, r.ValorJuros,
            r.ValorMulta, r.QuantidadeParcelas, r.Recorrencia is not null, pessoas.Length, r.ValoresPorPagador, contaUnica);
        // Uma conta por pagador: cada uma fica no nome de um dos pagadores.
        Guid[] pagadores = !contaUnica && pessoas.Length >= 2 ? pessoas : [r.PagadorId];
        return BuscarReceberAsync(criterio, pagadores, cancellationToken);
    }

    /// <summary>Valor líquido que fica gravado na 1ª parcela de cada conta criada pelo request.</summary>
    internal static decimal[] ValoresGravados(
        decimal original, decimal desconto, decimal juros, decimal multa, int parcelas,
        int pessoas, IReadOnlyList<decimal>? valoresPorPessoa, bool contaUnica)
    {
        var liquido = CalculoFinanceiro.ValorLiquido(original, desconto, juros, multa);
        IEnumerable<decimal> porConta = contaUnica || pessoas < 2
            ? [liquido]
            : valoresPorPessoa is { } valores && valores.Count == pessoas
                ? valores.Select(v => v + (liquido - original) / pessoas)
                : Enumerable.Repeat(liquido / pessoas, pessoas);
        var divisor = Math.Max(1, parcelas);
        return porConta.Select(v => Math.Round(v / divisor, 2, MidpointRounding.AwayFromZero)).Distinct().ToArray();
    }

    private static Criterio Montar(
        string? descricao, DateOnly vencimento, Guid formaPagamentoId, decimal original, decimal desconto, decimal juros,
        decimal multa, int parcelas, bool recorrente, int pessoas, IReadOnlyList<decimal>? valoresPorPessoa, bool contaUnica)
    {
        var valores = ValoresGravados(original, desconto, juros, multa, parcelas, pessoas, valoresPorPessoa, contaUnica);
        var dividido = parcelas > 1 || (!contaUnica && pessoas >= 2);
        return new Criterio(descricao, vencimento, formaPagamentoId, valores, dividido ? ToleranciaDividido : Tolerancia,
            Math.Max(1, parcelas), Avulso: parcelas <= 1 && !recorrente);
    }

    private async Task<bool> ForaDoAvisoAsync(Criterio c, CancellationToken cancellationToken) =>
        string.IsNullOrWhiteSpace(c.Descricao) || c.Valores.Length == 0
        || await dbContext.FormasPagamento.AsNoTracking().AnyAsync(f => f.Id == c.FormaPagamentoId && f.EhCartao, cancellationToken);

    private async Task<IReadOnlyList<ContaDuplicadaResponse>> BuscarPagarAsync(Criterio c, Guid recebedorId, CancellationToken cancellationToken)
    {
        if (await ForaDoAvisoAsync(c, cancellationToken)) return [];
        var termo = PadraoLike.Contem(c.Descricao!);
        var minimo = c.Valores.Min() - c.Tolerancia;
        var maximo = c.Valores.Max() + c.Tolerancia;
        var consulta =
            from x in dbContext.ContasPagar.AsNoTracking()
            join p in dbContext.Pessoas.AsNoTracking() on x.RecebedorId equals p.Id
            join s in dbContext.StatusContas.AsNoTracking() on x.StatusContaId equals s.Id
            where StatusEmAberto.Contains(x.StatusContaId)
                  && x.DataVencimento == c.Vencimento
                  && x.ValorLiquido >= minimo && x.ValorLiquido <= maximo
                  && x.QuantidadeParcelas == c.Parcelas
                  && (!c.Avulso || x.RegraRecorrenciaId == null)
                  && EF.Functions.Like(x.Descricao.ToLower(), termo, PadraoLike.Escape)
                  && (recebedorId == Guid.Empty || x.RecebedorId == recebedorId)
            orderby x.DataVencimento, x.Descricao
            select new ContaDuplicadaResponse(x.Id, x.Descricao, p.Nome, x.ValorLiquido, x.DataVencimento, s.Nome, s.Codigo);
        return Filtrar(await consulta.Take(MaximoItens * 4).ToListAsync(cancellationToken), c);
    }

    private async Task<IReadOnlyList<ContaDuplicadaResponse>> BuscarReceberAsync(Criterio c, Guid[] pagadores, CancellationToken cancellationToken)
    {
        if (await ForaDoAvisoAsync(c, cancellationToken)) return [];
        var termo = PadraoLike.Contem(c.Descricao!);
        var minimo = c.Valores.Min() - c.Tolerancia;
        var maximo = c.Valores.Max() + c.Tolerancia;
        var filtrarPagador = pagadores.Any(id => id != Guid.Empty);
        var consulta =
            from x in dbContext.ContasReceber.AsNoTracking()
            join p in dbContext.Pessoas.AsNoTracking() on x.PagadorId equals p.Id
            join s in dbContext.StatusContas.AsNoTracking() on x.StatusContaId equals s.Id
            where StatusEmAberto.Contains(x.StatusContaId)
                  && x.DataVencimento == c.Vencimento
                  && x.ValorLiquido >= minimo && x.ValorLiquido <= maximo
                  && x.QuantidadeParcelas == c.Parcelas
                  && (!c.Avulso || x.RegraRecorrenciaId == null)
                  && EF.Functions.Like(x.Descricao.ToLower(), termo, PadraoLike.Escape)
                  && (!filtrarPagador || pagadores.Contains(x.PagadorId))
            orderby x.DataVencimento, x.Descricao
            select new ContaDuplicadaResponse(x.Id, x.Descricao, p.Nome, x.ValorLiquido, x.DataVencimento, s.Nome, s.Codigo);
        return Filtrar(await consulta.Take(MaximoItens * 4).ToListAsync(cancellationToken), c);
    }

    /// <summary>Com vários valores possíveis (uma conta por pessoa), cada conta precisa bater com um deles.</summary>
    private static IReadOnlyList<ContaDuplicadaResponse> Filtrar(List<ContaDuplicadaResponse> contas, Criterio c) =>
        contas.Where(x => c.Valores.Any(v => Math.Abs(x.ValorLiquido - v) <= c.Tolerancia)).Take(MaximoItens).ToList();

    /// <summary>Sem <paramref name="criarMesmoAssim"/>, lança o aviso (409 na API, confirmação no MCP).</summary>
    public static void Garantir(IReadOnlyList<ContaDuplicadaResponse> duplicadas, bool criarMesmoAssim)
    {
        if (!criarMesmoAssim && duplicadas.Count > 0)
            throw new ContaDuplicadaException(duplicadas);
    }
}
