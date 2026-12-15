using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Domain.Financeiro;

namespace ControleFinanceiro.Application.Financeiro.Participantes;

/// <summary>Parte de uma conta atribuída a uma pessoa (o total da conta ou a cota da conta única).</summary>
public sealed class LinhaCotaPessoa
{
    public Guid ContaId { get; init; }
    public Guid? PessoaId { get; init; }
    public decimal Valor { get; init; }
    public Guid StatusContaId { get; init; }
    public DateOnly DataVencimento { get; init; }
    public DateOnly DataEmissao { get; init; }
    public bool Cartao { get; init; }
    public string Descricao { get; init; } = string.Empty;
}

/// <summary>
/// Agregações por pessoa que respeitam a conta única: conta sem participantes conta inteira no
/// responsável (pagador); conta dividida conta a cota de cada participante. Vale para contas a
/// pagar e para contas a receber pelo lado do pagador (as cotas de receber são dos pagadores).
/// </summary>
public static class CotasPorPessoa
{
    public static IQueryable<LinhaCotaPessoa> PorPagador(IFinanceiroDbContext db, IQueryable<ContaPagar> contas) =>
        contas
            .Where(c => !db.ParticipantesConta.Any(p => p.ContaPagarId == c.Id))
            .Select(c => new LinhaCotaPessoa
            {
                ContaId = c.Id, PessoaId = c.PagadorId, Valor = c.ValorLiquido, StatusContaId = c.StatusContaId,
                DataVencimento = c.DataVencimento, DataEmissao = c.DataEmissao, Cartao = c.CartaoId != null, Descricao = c.Descricao
            })
            .Concat(
                from c in contas
                join p in db.ParticipantesConta on (Guid?)c.Id equals p.ContaPagarId
                select new LinhaCotaPessoa
                {
                    ContaId = c.Id, PessoaId = (Guid?)p.PessoaId, Valor = p.Valor, StatusContaId = c.StatusContaId,
                    DataVencimento = c.DataVencimento, DataEmissao = c.DataEmissao, Cartao = c.CartaoId != null, Descricao = c.Descricao
                });

    public static IQueryable<LinhaCotaPessoa> PorPagador(IFinanceiroDbContext db, IQueryable<ContaReceber> contas) =>
        contas
            .Where(c => !db.ParticipantesConta.Any(p => p.ContaReceberId == c.Id))
            .Select(c => new LinhaCotaPessoa
            {
                ContaId = c.Id, PessoaId = (Guid?)c.PagadorId, Valor = c.ValorLiquido, StatusContaId = c.StatusContaId,
                DataVencimento = c.DataVencimento, DataEmissao = c.DataEmissao, Cartao = c.CartaoId != null, Descricao = c.Descricao
            })
            .Concat(
                from c in contas
                join p in db.ParticipantesConta on (Guid?)c.Id equals p.ContaReceberId
                select new LinhaCotaPessoa
                {
                    ContaId = c.Id, PessoaId = (Guid?)p.PessoaId, Valor = p.Valor, StatusContaId = c.StatusContaId,
                    DataVencimento = c.DataVencimento, DataEmissao = c.DataEmissao, Cartao = c.CartaoId != null, Descricao = c.Descricao
                });
}
