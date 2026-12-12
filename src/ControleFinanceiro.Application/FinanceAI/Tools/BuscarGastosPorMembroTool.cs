using System.Text.Json;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.FinanceAI.Agente;
using ControleFinanceiro.Domain.Financeiro;
using ControleFinanceiro.Domain.Identidade;
using ControleFinanceiro.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Application.FinanceAI.Tools;

public sealed class BuscarGastosPorMembroTool(IAppDbContext db, IClock clock) : IFinanceTool
{
    public string Name => "buscar_gastos_por_membro";
    public string Description => "Retorna gastos de um membro em um período. Administrador pode consultar qualquer pessoa; Membro deve informar o próprio membroId.";
    public string InputSchema => """
        {
          "type": "object",
          "properties": {
            "mes": { "type": "integer", "description": "Mês (1-12); padrão: mês atual" },
            "ano": { "type": "integer", "description": "Ano (ex: 2026); padrão: ano atual" },
            "membroId": { "type": "string", "description": "ID da pessoa (opcional). Se omitido, retorna todos (apenas Administrador)." }
          },
          "required": []
        }
        """;

    public async Task<string> ExecuteAsync(string inputJson, ToolContext context, CancellationToken cancellationToken)
    {
        var args = ArgumentosFerramenta.De(inputJson, DataReferencia.Hoje(clock));
        var (mes, ano) = args.MesAno(DataReferencia.Hoje(clock));
        Guid? membroId = args.Id("membroId");

        // Membro deve informar membroId (próprio) — não pode listar todos
        if (context.Papel != PapelFamilia.Administrador && !membroId.HasValue)
            return JsonSerializer.Serialize(new { erro = "Informe o membroId para consultar seus gastos." });

        var inicio = new DateOnly(ano, mes, 1);
        var fim = inicio.AddMonths(1).AddDays(-1);

        var query =
            from cp in db.ContasPagar.AsNoTracking()
            join p in db.Pessoas on cp.PagadorId equals p.Id into pj
            from p in pj.DefaultIfEmpty()
            where cp.DataVencimento >= inicio && cp.DataVencimento <= fim
               && cp.StatusContaId != StatusConta.CanceladaId
            select new { cp, NomeMembro = p != null ? p.Nome : "Sem membro" };

        if (membroId.HasValue)
            query = query.Where(x => x.cp.PagadorId == membroId.Value);

        var gastos = await query
            .GroupBy(x => new { x.cp.PagadorId, x.NomeMembro })
            .Select(g => new
            {
                membroId = g.Key.PagadorId,
                nome = g.Key.NomeMembro,
                total = g.Sum(x => x.cp.ValorLiquido),
                quantidadeLancamentos = g.Count()
            })
            .OrderByDescending(g => g.total)
            .ToListAsync(cancellationToken);

        return JsonSerializer.Serialize(new
        {
            periodo = $"{mes:D2}/{ano}",
            totalGeral = gastos.Sum(g => g.total),
            responsaveis = gastos
        });
    }
}
