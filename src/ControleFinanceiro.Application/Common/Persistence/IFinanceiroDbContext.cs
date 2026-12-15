using ControleFinanceiro.Domain.Common;
using ControleFinanceiro.Domain.Financeiro;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Application.Common.Persistence;

public interface IFinanceiroDbContext
{
    DbSet<ContaPagar> ContasPagar { get; }
    DbSet<ContaReceber> ContasReceber { get; }
    DbSet<RateioContaGerencial> RateiosContaGerencial { get; }
    DbSet<ParticipanteConta> ParticipantesConta { get; }
    DbSet<MetaOrcamento> MetasOrcamento { get; }
    DbSet<MovimentacaoFinanceira> MovimentacoesFinanceiras { get; }
    DbSet<FaturaCartao> FaturasCartao { get; }
    DbSet<RegraRecorrencia> RegrasRecorrencia { get; }
    DbSet<Transferencia> Transferencias { get; }
    DbSet<Plano> Planos { get; }
    DbSet<Investimento> Investimentos { get; }
    DbSet<FechamentoMensal> FechamentosMensais { get; }
    DbSet<ChaveIdempotencia> ChavesIdempotencia { get; }
}

public interface IReadOnlyFinanceiroDbContext
{
    IQueryable<ContaPagar> ContasPagar { get; }
    IQueryable<ContaReceber> ContasReceber { get; }
    IQueryable<RateioContaGerencial> RateiosContaGerencial { get; }
    IQueryable<ParticipanteConta> ParticipantesConta { get; }
    IQueryable<MetaOrcamento> MetasOrcamento { get; }
    IQueryable<MovimentacaoFinanceira> MovimentacoesFinanceiras { get; }
    IQueryable<FaturaCartao> FaturasCartao { get; }
    IQueryable<RegraRecorrencia> RegrasRecorrencia { get; }
    IQueryable<Transferencia> Transferencias { get; }
    IQueryable<Plano> Planos { get; }
    IQueryable<Investimento> Investimentos { get; }
    IQueryable<FechamentoMensal> FechamentosMensais { get; }
}
