using System.Text.Json;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.Common.Validation;
using ControleFinanceiro.Application.FinanceAI.Agente;
using ControleFinanceiro.Domain.Financeiro;
using ControleFinanceiro.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Application.FinanceAI.Tools;

public sealed class BuscarMovimentacoesTool(IAppDbContext db, IClock clock) : IFinanceTool
{
    public string Name => "buscar_movimentacoes";
    public string Description => "Lista movimentações financeiras (transações) com detalhes. Use para 'extrato da conta', 'últimas movimentações', 'transações do mês', 'o que entrou/saiu na conta'. Pode filtrar por mês/ano, conta bancária e tipo (entrada/saída).";
    public string InputSchema => """
        {
          "type": "object",
          "properties": {
            "mes":  { "type": "integer", "description": "Mês (1-12); padrão: mês atual" },
            "ano":  { "type": "integer", "description": "Ano (ex: 2026); padrão: ano atual" },
            "contaBancariaId": { "type": "string", "description": "ID da conta bancária para filtrar (opcional)" },
            "tipo": { "type": "string", "description": "Filtrar por tipo: entrada ou saida (opcional)" },
            "limite": { "type": "integer", "description": "Quantidade máxima de registros (1-50, padrão 30)" }
          },
          "required": []
        }
        """;

    public async Task<string> ExecuteAsync(string inputJson, ToolContext context, CancellationToken cancellationToken)
    {
        var args = ArgumentosFerramenta.De(inputJson, DataReferencia.Hoje(clock));
        var (mes, ano) = args.MesAno(DataReferencia.Hoje(clock));
        var tipoStr = args.Texto("tipo");
        var limite = Math.Min(args.Inteiro("limite", 1) ?? 30, 50);

        Guid? contaBancariaId = args.Id("contaBancariaId");
        TipoMovimentacao? tipo = tipoStr?.ToLowerInvariant() switch
        {
            "entrada" => TipoMovimentacao.Entrada,
            "saida" or "saída" => TipoMovimentacao.Saida,
            _ => null
        };
        if (tipoStr is not null && tipo is null)
            throw ValidationExceptionFactory.Create("tipo", $"'{tipoStr}' não é um tipo válido. Use: entrada ou saida.");

        var inicio = new DateOnly(ano, mes, 1);
        var fim = inicio.AddMonths(1).AddDays(-1);

        var query =
            from m in db.MovimentacoesFinanceiras.AsNoTracking()
            join sm in db.StatusMovimentacoes.AsNoTracking() on m.StatusMovimentacaoId equals sm.Id
            where m.DataMovimentacao >= inicio && m.DataMovimentacao <= fim
               && m.StatusMovimentacaoId != StatusMovimentacao.CanceladaId
               && m.Natureza == NaturezaMovimentacao.Realizada
            select new { m, StatusNome = sm.Nome };

        if (contaBancariaId.HasValue)
            query = query.Where(x => x.m.ContaBancariaId == contaBancariaId.Value);

        if (tipo.HasValue)
            query = query.Where(x => x.m.Tipo == tipo.Value);

        var total = await query.CountAsync(cancellationToken);

        var movimentacoes = await (
            from x in query
            join cb in db.ContasBancarias.AsNoTracking() on x.m.ContaBancariaId equals cb.Id into cbGroup
            from cb in cbGroup.DefaultIfEmpty()
            orderby x.m.DataMovimentacao descending
            select new
            {
                id = x.m.Id,
                data = x.m.DataMovimentacao.ToString("dd/MM/yyyy"),
                tipo = x.m.Tipo == TipoMovimentacao.Entrada ? "Entrada" : "Saída",
                valor = x.m.Valor,
                conta = cb != null ? cb.Nome : null,
                status = x.StatusNome,
                observacao = x.m.Observacao
            }
        ).Take(limite).ToListAsync(cancellationToken);

        var totalEntradas = await query
            .Where(x => x.m.Tipo == TipoMovimentacao.Entrada)
            .SumAsync(x => x.m.Valor, cancellationToken);

        var totalSaidas = await query
            .Where(x => x.m.Tipo == TipoMovimentacao.Saida)
            .SumAsync(x => x.m.Valor, cancellationToken);

        return JsonSerializer.Serialize(new
        {
            periodo = $"{mes:D2}/{ano}",
            totalRegistros = total,
            exibindo = movimentacoes.Count,
            totalEntradas,
            totalSaidas,
            saldoPeriodo = totalEntradas - totalSaidas,
            movimentacoes
        });
    }
}
