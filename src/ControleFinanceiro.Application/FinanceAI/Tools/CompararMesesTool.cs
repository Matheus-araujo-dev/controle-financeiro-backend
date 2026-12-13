using System.Text.Json;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.Common.Validation;
using ControleFinanceiro.Application.FinanceAI.Agente;
using ControleFinanceiro.Domain.Financeiro;
using ControleFinanceiro.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Application.FinanceAI.Tools;

public sealed class CompararMesesTool(IAppDbContext db, IClock clock) : IFinanceTool
{
    public string Name => "comparar_meses";
    public string Description => "Compara dois meses lado a lado: total de despesas, receitas, saldo e maiores categorias. Útil para 'comparar outubro com setembro', 'evolução mês a mês', 'gastei mais ou menos?'.";
    public string InputSchema => """
        {
          "type": "object",
          "properties": {
            "mes1": { "type": "integer", "description": "Primeiro mês (1-12)" },
            "ano1": { "type": "integer", "description": "Ano do primeiro mês; padrão: ano atual" },
            "mes2": { "type": "integer", "description": "Segundo mês (1-12)" },
            "ano2": { "type": "integer", "description": "Ano do segundo mês; padrão: ano atual" }
          },
          "required": ["mes1", "mes2"]
        }
        """;

    public async Task<string> ExecuteAsync(string inputJson, ToolContext context, CancellationToken cancellationToken)
    {
        var args = ArgumentosFerramenta.De(inputJson, DataReferencia.Hoje(clock));
        var anoAtual = DataReferencia.Hoje(clock).Year;
        var mes1 = args.Inteiro("mes1", 1, 12) ?? throw ValidationExceptionFactory.Create("mes1", "Informe o primeiro mês (1-12).");
        var ano1 = args.Inteiro("ano1", 2000, 2100) ?? anoAtual;
        var mes2 = args.Inteiro("mes2", 1, 12) ?? throw ValidationExceptionFactory.Create("mes2", "Informe o segundo mês (1-12).");
        var ano2 = args.Inteiro("ano2", 2000, 2100) ?? anoAtual;

        var resumo1 = await CalcularResumoAsync(mes1, ano1, cancellationToken);
        var resumo2 = await CalcularResumoAsync(mes2, ano2, cancellationToken);

        var diffDespesas = resumo2.TotalDespesas - resumo1.TotalDespesas;
        var diffReceitas = resumo2.TotalReceitas - resumo1.TotalReceitas;

        return JsonSerializer.Serialize(new
        {
            periodo1 = new
            {
                periodo = $"{mes1:D2}/{ano1}",
                totalDespesas = resumo1.TotalDespesas,
                totalReceitas = resumo1.TotalReceitas,
                saldo = resumo1.TotalReceitas - resumo1.TotalDespesas,
                maioresCategorias = resumo1.TopCategorias
            },
            periodo2 = new
            {
                periodo = $"{mes2:D2}/{ano2}",
                totalDespesas = resumo2.TotalDespesas,
                totalReceitas = resumo2.TotalReceitas,
                saldo = resumo2.TotalReceitas - resumo2.TotalDespesas,
                maioresCategorias = resumo2.TopCategorias
            },
            variacao = new
            {
                despesas = diffDespesas,
                despesasPercent = resumo1.TotalDespesas != 0
                    ? Math.Round((double)diffDespesas / (double)resumo1.TotalDespesas * 100, 1) : 0,
                receitas = diffReceitas,
                receitasPercent = resumo1.TotalReceitas != 0
                    ? Math.Round((double)diffReceitas / (double)resumo1.TotalReceitas * 100, 1) : 0
            }
        });
    }

    private async Task<ResumoMes> CalcularResumoAsync(int mes, int ano, CancellationToken ct)
    {
        var inicio = new DateOnly(ano, mes, 1);
        var fim = inicio.AddMonths(1).AddDays(-1);

        var despesas = await db.ContasPagar
            .AsNoTracking()
            .Where(c => c.DataVencimento >= inicio && c.DataVencimento <= fim
                     && c.StatusContaId != StatusConta.CanceladaId)
            .SumAsync(c => c.ValorLiquido, ct);

        var receitas = await db.ContasReceber
            .AsNoTracking()
            .Where(c => c.DataVencimento >= inicio && c.DataVencimento <= fim
                     && c.StatusContaId != StatusConta.CanceladaId)
            .SumAsync(c => c.ValorLiquido, ct);

        var topCategorias = await (
            from r in db.RateiosContaGerencial.AsNoTracking()
            join cp in db.ContasPagar.AsNoTracking() on r.ContaPagarId equals cp.Id
            join cg in db.ContasGerenciais.AsNoTracking() on r.ContaGerencialId equals cg.Id
            where r.ContaPagarId.HasValue
               && cp.DataVencimento >= inicio && cp.DataVencimento <= fim
               && cp.StatusContaId != StatusConta.CanceladaId
            group r by new { cg.Id, cg.Descricao } into g
            orderby g.Sum(r => r.Valor) descending
            select new { categoria = g.Key.Descricao, total = g.Sum(r => r.Valor) }
        ).Take(5).ToListAsync(ct);

        return new ResumoMes(despesas, receitas, topCategorias.Select(c => new CategoriaResumo(c.categoria, c.total)).ToArray());
    }

    private sealed record ResumoMes(decimal TotalDespesas, decimal TotalReceitas, CategoriaResumo[] TopCategorias);
    private sealed record CategoriaResumo(string Categoria, decimal Total);
}
