using System.Text.Json;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.FinanceAI.Agente;
using ControleFinanceiro.Domain.Financeiro;
using ControleFinanceiro.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Application.FinanceAI.Tools;

public sealed class BuscarResumoMensalTool(IAppDbContext db, IClock clock) : IFinanceTool
{
    public string Name => "buscar_resumo_mensal";
    public string Description => "Retorna resumo financeiro mensal: total a pagar, total a receber, saldo projetado e maiores categorias de despesa. Use para visão geral do mês, contas a pagar pendentes ou relatório mensal. NÃO use para consultar saldo de conta bancária específica — use buscar_saldo_atual para isso.";
    public string InputSchema => """
        {
          "type": "object",
          "properties": {
            "mes": { "type": "integer", "description": "Mês (1-12); padrão: mês atual" },
            "ano": { "type": "integer", "description": "Ano (ex: 2026); padrão: ano atual" }
          },
          "required": []
        }
        """;

    public async Task<string> ExecuteAsync(string inputJson, ToolContext context, CancellationToken cancellationToken)
    {
        var args = ArgumentosFerramenta.De(inputJson, DataReferencia.Hoje(clock));
        var (mes, ano) = args.MesAno(DataReferencia.Hoje(clock));

        var inicio = new DateOnly(ano, mes, 1);
        var fim = inicio.AddMonths(1).AddDays(-1);
        var hoje = DataReferencia.Hoje(clock);

        var aPagar = await db.ContasPagar
            .AsNoTracking()
            .Where(c => c.DataVencimento >= inicio && c.DataVencimento <= fim
                     && c.StatusContaId != StatusConta.LiquidadaId
                     && c.StatusContaId != StatusConta.CanceladaId)
            .SumAsync(c => c.ValorLiquido, cancellationToken);

        var aReceber = await db.ContasReceber
            .AsNoTracking()
            .Where(c => c.DataVencimento >= inicio && c.DataVencimento <= fim
                     && c.StatusContaId != StatusConta.LiquidadaId
                     && c.StatusContaId != StatusConta.CanceladaId)
            .SumAsync(c => c.ValorLiquido, cancellationToken);

        var maioresCategorias = await (
            from r in db.RateiosContaGerencial
            join cp in db.ContasPagar on r.ContaPagarId equals cp.Id
            join cg in db.ContasGerenciais on r.ContaGerencialId equals cg.Id
            where r.ContaPagarId.HasValue
               && cp.DataVencimento >= inicio && cp.DataVencimento <= fim
               && cp.StatusContaId != StatusConta.CanceladaId
            group r by new { cg.Id, cg.Descricao } into g
            orderby g.Sum(r => r.Valor) descending
            select new { categoria = g.Key.Descricao, total = g.Sum(r => r.Valor) }
        ).Take(5).AsNoTracking().ToListAsync(cancellationToken);

        var saldoAtual = await SaldoContasBancarias.TotalAsync(db, hoje, cancellationToken);

        return JsonSerializer.Serialize(new
        {
            periodo = $"{mes:D2}/{ano}",
            saldoAtual,
            totalAPagar = aPagar,
            totalAReceber = aReceber,
            saldoProjetado = saldoAtual + aReceber - aPagar,
            maioresDespesas = maioresCategorias
        });
    }
}
