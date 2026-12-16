using ControleFinanceiro.Application.Dashboard;
using System.Text.Json;
using System.Text.Json.Nodes;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.Financeiro.Participantes;
using ControleFinanceiro.Application.Financeiro.Faturas;
using ControleFinanceiro.Domain.Financeiro;
using ControleFinanceiro.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Application.FinanceAI.Tools;

public sealed class GerarRelatorioTool(IAppDbContext db, IClock clock) : IFinanceTool
{
    public string Name => "gerar_relatorio";
    public string Description => "Gera dados consolidados para relatório financeiro mensal completo (totais pela regra única do resultado do mês: vencimento, sem canceladas, item de cartão uma vez, conta da fatura fora): despesas e receitas por categoria, despesas por responsável (pagador), contas vencidas e indicadores. O LLM deve formatar a resposta de forma amigável.";
    public string InputSchema => """
        {
          "type": "object",
          "properties": {
            "mes": { "type": "integer", "description": "Mês (1-12)" },
            "ano": { "type": "integer", "description": "Ano (ex: 2026)" }
          },
          "required": ["mes", "ano"]
        }
        """;

    public async Task<string> ExecuteAsync(string inputJson, ToolContext context, CancellationToken cancellationToken)
    {
        var input = JsonNode.Parse(inputJson);
        var mes = input?["mes"]?.GetValue<int>() ?? DataReferencia.Hoje(clock).Month;
        var ano = input?["ano"]?.GetValue<int>() ?? DataReferencia.Hoje(clock).Year;

        var inicio = new DateOnly(ano, mes, 1);
        var fim = inicio.AddMonths(1).AddDays(-1);
        var hoje = DataReferencia.Hoje(clock);

        var despesasPorCategoria = await (
            from r in db.RateiosContaGerencial.AsNoTracking()
            join cp in ResultadoMes.Despesas(db, inicio, fim) on r.ContaPagarId equals cp.Id
            join cg in db.ContasGerenciais.AsNoTracking() on r.ContaGerencialId equals cg.Id
            where r.ContaPagarId.HasValue
            group r by cg.Descricao into g
            orderby g.Sum(r => r.Valor) descending
            select new { categoria = g.Key, total = g.Sum(r => r.Valor) }
        ).ToListAsync(cancellationToken);

        var receitasPorCategoria = await (
            from r in db.RateiosContaGerencial.AsNoTracking()
            join cr in ResultadoMes.Receitas(db, inicio, fim) on r.ContaReceberId equals cr.Id
            join cg in db.ContasGerenciais.AsNoTracking() on r.ContaGerencialId equals cg.Id
            where r.ContaReceberId.HasValue
            group r by cg.Descricao into g
            orderby g.Sum(r => r.Valor) descending
            select new { categoria = g.Key, total = g.Sum(r => r.Valor) }
        ).ToListAsync(cancellationToken);

        // LOG-14: responsável é quem paga (pagador), não o fornecedor.
        // Conta única dividida: cada participante entra com a sua cota.
        var cotas = await CotasPorPessoa.PorPagador(db, ResultadoMes.Despesas(db, inicio, fim))
            .Where(l => l.PessoaId != null)
            .GroupBy(l => l.PessoaId)
            .Select(g => new { PessoaId = g.Key!.Value, Total = g.Sum(l => l.Valor) })
            .ToListAsync(cancellationToken);
        var idsResponsaveis = cotas.Select(c => c.PessoaId).ToList();
        var nomesResponsaveis = await db.Pessoas.AsNoTracking().Where(p => idsResponsaveis.Contains(p.Id))
            .ToDictionaryAsync(p => p.Id, p => p.Nome, cancellationToken);
        var despesasPorResponsavel = cotas
            .Where(c => nomesResponsaveis.ContainsKey(c.PessoaId))
            .GroupBy(c => nomesResponsaveis[c.PessoaId])
            .Select(g => new { responsavel = g.Key, total = g.Sum(c => c.Total) })
            .OrderByDescending(g => g.total)
            .Take(10)
            .ToList();

        // Totais pela regra única do resultado do mês; categorias sem rateio entram em "Sem categoria"
        // para que a soma por categoria feche com o total (antes o total era a soma dos rateios e
        // contas sem rateio sumiam do resultado).
        var totais = await ResultadoMes.TotaisAsync(db, inicio, fim, cancellationToken);
        var totalDespesas = totais.Despesas;
        var totalReceitas = totais.Receitas;
        var semCategoriaDespesa = totalDespesas - despesasPorCategoria.Sum(d => d.total);
        if (semCategoriaDespesa != 0)
            despesasPorCategoria.Add(new { categoria = "Sem categoria", total = semCategoriaDespesa });
        var semCategoriaReceita = totalReceitas - receitasPorCategoria.Sum(r => r.total);
        if (semCategoriaReceita != 0)
            receitasPorCategoria.Add(new { categoria = "Sem categoria", total = semCategoriaReceita });

        // LOG-14: o job muda Pendente vencida para Vencida; Parcial vencida também está em atraso.
        var vencidas = await db.ContasPagar
            .AsNoTracking()
            .Where(c => c.DataVencimento >= inicio && c.DataVencimento <= fim && c.DataVencimento < hoje
                     && (c.StatusContaId == StatusConta.VencidaId
                         || c.StatusContaId == StatusConta.PendenteId
                         || c.StatusContaId == StatusConta.ParcialId))
            .Select(c => c.ValorLiquido - (db.MovimentacoesFinanceiras
                .Where(m => m.ContaPagarId == c.Id && m.Natureza == NaturezaMovimentacao.Realizada
                    && m.StatusMovimentacaoId != StatusMovimentacao.CanceladaId)
                .Sum(m => (decimal?)m.Valor) ?? 0m))
            .ToListAsync(cancellationToken);
        var contasVencidas = vencidas.Count;
        var valorVencido = vencidas.Sum();

        var contasPagas = await db.ContasPagar
            .AsNoTracking()
            .Where(c => c.DataVencimento >= inicio && c.DataVencimento <= fim
                     && c.StatusContaId == StatusConta.LiquidadaId)
            .CountAsync(cancellationToken);

        var contasPendentes = await db.ContasPagar
            .AsNoTracking()
            .Where(c => c.DataVencimento >= inicio && c.DataVencimento <= fim
                     && (c.StatusContaId == StatusConta.PendenteId || c.StatusContaId == StatusConta.ParcialId))
            .CountAsync(cancellationToken);

        return JsonSerializer.Serialize(new
        {
            periodo = $"{mes:D2}/{ano}",
            resumo = new
            {
                totalDespesas,
                totalReceitas,
                saldo = totalReceitas - totalDespesas
            },
            despesasPorCategoria,
            receitasPorCategoria,
            despesasPorResponsavel,
            indicadores = new
            {
                contasPagas,
                contasPendentes,
                contasVencidas,
                valorVencido
            }
        });
    }
}
