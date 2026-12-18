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

    /// <summary>Uma conta que o request grava: a pessoa dona dela (só na divisão "uma conta por pessoa") e o valor da 1ª parcela.</summary>
    internal sealed record ContaGravada(Guid? PessoaId, decimal Valor);

    private sealed record Criterio(
        string? Descricao, DateOnly Vencimento, Guid FormaPagamentoId, ContaGravada[] Contas, decimal Tolerancia,
        int Parcelas, bool Avulso);

    public Task<IReadOnlyList<ContaDuplicadaResponse>> BuscarPagarAsync(CriarContaPagarRequest r, CancellationToken cancellationToken)
    {
        var pessoas = ParticipantesContaHelper.Normalizar(r.PagadoresAdicionaisIds);
        var criterio = Montar(r.Descricao, r.DataVencimento, r.FormaPagamentoId, r.ValorOriginal, r.ValorDesconto, r.ValorJuros,
            r.ValorMulta, r.QuantidadeParcelas, r.Recorrencia is not null, pessoas, r.ValoresPorPagador,
            ParticipantesContaHelper.EhContaUnica(r.ModoDivisao, pessoas.Length));
        return BuscarPagarAsync(criterio, r.RecebedorId, cancellationToken);
    }

    public Task<IReadOnlyList<ContaDuplicadaResponse>> BuscarReceberAsync(CriarContaReceberRequest r, CancellationToken cancellationToken)
    {
        var pessoas = ParticipantesContaHelper.Normalizar(r.PagadoresAdicionaisIds);
        var contaUnica = ParticipantesContaHelper.EhContaUnica(r.ModoDivisao, pessoas.Length);
        var criterio = Montar(r.Descricao, r.DataVencimento, r.FormaPagamentoId, r.ValorOriginal, r.ValorDesconto, r.ValorJuros,
            r.ValorMulta, r.QuantidadeParcelas, r.Recorrencia is not null, pessoas, r.ValoresPorPagador, contaUnica);
        // Sem divisão por pessoa, a conta fica no PagadorId informado.
        if (criterio.Contas.All(c => c.PessoaId is null) && r.PagadorId != Guid.Empty)
            criterio = criterio with { Contas = criterio.Contas.Select(c => c with { PessoaId = r.PagadorId }).ToArray() };
        return BuscarReceberAsync(criterio, cancellationToken);
    }

    /// <summary>
    /// Contas que o request grava, com o valor líquido da 1ª parcela de cada uma. Em "uma conta por
    /// pessoa" o valor fica amarrado à pessoa (A=30/B=70 não casa com uma conta de A de 70).
    /// </summary>
    internal static ContaGravada[] ContasGravadas(
        decimal original, decimal desconto, decimal juros, decimal multa, int parcelas,
        IReadOnlyList<Guid> pessoas, IReadOnlyList<decimal>? valoresPorPessoa, bool contaUnica)
    {
        var liquido = CalculoFinanceiro.ValorLiquido(original, desconto, juros, multa);
        var divisor = Math.Max(1, parcelas);
        decimal Parcela(decimal v) => Math.Round(v / divisor, 2, MidpointRounding.AwayFromZero);
        if (contaUnica || pessoas.Count < 2)
            return [new ContaGravada(null, Parcela(liquido))];
        var n = pessoas.Count;
        return pessoas.Select((pessoa, i) => new ContaGravada(pessoa, Parcela(
                valoresPorPessoa is { } valores && valores.Count == n
                    ? valores[i] + (liquido - original) / n
                    : liquido / n)))
            .ToArray();
    }

    private static Criterio Montar(
        string? descricao, DateOnly vencimento, Guid formaPagamentoId, decimal original, decimal desconto, decimal juros,
        decimal multa, int parcelas, bool recorrente, IReadOnlyList<Guid> pessoas, IReadOnlyList<decimal>? valoresPorPessoa, bool contaUnica)
    {
        var contas = ContasGravadas(original, desconto, juros, multa, parcelas, pessoas, valoresPorPessoa, contaUnica);
        var dividido = parcelas > 1 || (!contaUnica && pessoas.Count >= 2);
        return new Criterio(descricao, vencimento, formaPagamentoId, contas, dividido ? ToleranciaDividido : Tolerancia,
            Math.Max(1, parcelas), Avulso: parcelas <= 1 && !recorrente);
    }

    private async Task<bool> ForaDoAvisoAsync(Criterio c, CancellationToken cancellationToken) =>
        string.IsNullOrWhiteSpace(c.Descricao) || c.Contas.Length == 0
        || await dbContext.FormasPagamento.AsNoTracking().AnyAsync(f => f.Id == c.FormaPagamentoId && f.EhCartao, cancellationToken);

    /// <summary>
    /// Filtro no banco: (pessoa = P1 e valor ≈ V1) ou (pessoa = P2 e valor ≈ V2)…, para a janela de
    /// resultados conter só contas que batem de fato (nada de cortar antes de filtrar o valor).
    /// </summary>
    private static System.Linq.Expressions.Expression<Func<T, bool>> PessoaEValor<T>(
        ContaGravada[] contas, decimal tolerancia,
        System.Linq.Expressions.Expression<Func<T, Guid?>> pessoa,
        System.Linq.Expressions.Expression<Func<T, decimal>> valor)
    {
        var x = System.Linq.Expressions.Expression.Parameter(typeof(T), "x");
        var pessoaX = new TrocaParametro(pessoa.Parameters[0], x).Visit(pessoa.Body)!;
        var valorX = new TrocaParametro(valor.Parameters[0], x).Visit(valor.Body)!;
        System.Linq.Expressions.Expression? corpo = null;
        foreach (var conta in contas)
        {
            System.Linq.Expressions.Expression condicao = System.Linq.Expressions.Expression.AndAlso(
                System.Linq.Expressions.Expression.GreaterThanOrEqual(valorX, System.Linq.Expressions.Expression.Constant(conta.Valor - tolerancia)),
                System.Linq.Expressions.Expression.LessThanOrEqual(valorX, System.Linq.Expressions.Expression.Constant(conta.Valor + tolerancia)));
            if (conta.PessoaId is { } id)
                condicao = System.Linq.Expressions.Expression.AndAlso(condicao,
                    System.Linq.Expressions.Expression.Equal(pessoaX, System.Linq.Expressions.Expression.Constant((Guid?)id, typeof(Guid?))));
            corpo = corpo is null ? condicao : System.Linq.Expressions.Expression.OrElse(corpo, condicao);
        }
        return System.Linq.Expressions.Expression.Lambda<Func<T, bool>>(corpo!, x);
    }

    private sealed class TrocaParametro(System.Linq.Expressions.ParameterExpression de, System.Linq.Expressions.ParameterExpression para)
        : System.Linq.Expressions.ExpressionVisitor
    {
        protected override System.Linq.Expressions.Expression VisitParameter(System.Linq.Expressions.ParameterExpression node) =>
            node == de ? para : base.VisitParameter(node);
    }

    private async Task<IReadOnlyList<ContaDuplicadaResponse>> BuscarPagarAsync(Criterio c, Guid recebedorId, CancellationToken cancellationToken)
    {
        if (await ForaDoAvisoAsync(c, cancellationToken)) return [];
        var termo = PadraoLike.Contem(c.Descricao!);
        var contas = dbContext.ContasPagar.AsNoTracking()
            .Where(PessoaEValor<ContaPagar>(c.Contas, c.Tolerancia, x => x.PagadorId, x => x.ValorLiquido));
        var consulta =
            from x in contas
            join p in dbContext.Pessoas.AsNoTracking() on x.RecebedorId equals p.Id
            join s in dbContext.StatusContas.AsNoTracking() on x.StatusContaId equals s.Id
            where StatusEmAberto.Contains(x.StatusContaId)
                  && x.DataVencimento == c.Vencimento
                  && x.QuantidadeParcelas == c.Parcelas
                  && (!c.Avulso || x.RegraRecorrenciaId == null)
                  && EF.Functions.Like(x.Descricao.ToLower(), termo, PadraoLike.Escape)
                  && (recebedorId == Guid.Empty || x.RecebedorId == recebedorId)
            orderby x.DataVencimento, x.Descricao
            select new ContaDuplicadaResponse(x.Id, x.Descricao, p.Nome, x.ValorLiquido, x.DataVencimento, s.Nome, s.Codigo);
        return await consulta.Take(MaximoItens).ToListAsync(cancellationToken);
    }

    private async Task<IReadOnlyList<ContaDuplicadaResponse>> BuscarReceberAsync(Criterio c, CancellationToken cancellationToken)
    {
        if (await ForaDoAvisoAsync(c, cancellationToken)) return [];
        var termo = PadraoLike.Contem(c.Descricao!);
        var contas = dbContext.ContasReceber.AsNoTracking()
            .Where(PessoaEValor<ContaReceber>(c.Contas, c.Tolerancia, x => (Guid?)x.PagadorId, x => x.ValorLiquido));
        var consulta =
            from x in contas
            join p in dbContext.Pessoas.AsNoTracking() on x.PagadorId equals p.Id
            join s in dbContext.StatusContas.AsNoTracking() on x.StatusContaId equals s.Id
            where StatusEmAberto.Contains(x.StatusContaId)
                  && x.DataVencimento == c.Vencimento
                  && x.QuantidadeParcelas == c.Parcelas
                  && (!c.Avulso || x.RegraRecorrenciaId == null)
                  && EF.Functions.Like(x.Descricao.ToLower(), termo, PadraoLike.Escape)
            orderby x.DataVencimento, x.Descricao
            select new ContaDuplicadaResponse(x.Id, x.Descricao, p.Nome, x.ValorLiquido, x.DataVencimento, s.Nome, s.Codigo);
        return await consulta.Take(MaximoItens).ToListAsync(cancellationToken);
    }

    /// <summary>Sem <paramref name="criarMesmoAssim"/>, lança o aviso (409 na API, confirmação no MCP).</summary>
    public static void Garantir(IReadOnlyList<ContaDuplicadaResponse> duplicadas, bool criarMesmoAssim)
    {
        if (!criarMesmoAssim && duplicadas.Count > 0)
            throw new ContaDuplicadaException(duplicadas);
    }
}
