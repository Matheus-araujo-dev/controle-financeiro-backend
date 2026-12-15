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
    public string Description => "Lista movimentações financeiras (transações) com detalhes. Use para 'extrato da conta', 'últimas movimentações', 'transações do mês', 'o que entrou/saiu na conta'. Pode filtrar por mês/ano ou período, conta bancária, tipo (entrada/saída) e busca na observação, com paginação (pagina/limite até 1000).";
    public string InputSchema => """
        {
          "type": "object",
          "properties": {
            "mes":  { "type": "integer", "description": "Mês (1-12); padrão: mês atual" },
            "ano":  { "type": "integer", "description": "Ano (ex: 2026); padrão: ano atual" },
            "contaBancariaId": { "type": "string", "description": "ID da conta bancária para filtrar (opcional)" },
            "tipo": { "type": "string", "description": "Filtrar por tipo: entrada ou saida (opcional)" },
            "busca": { "type": "string", "description": "Busca parcial na observação" },
            "dataDe": { "type": "string", "description": "Data a partir de (DD/MM/YYYY ou YYYY-MM-DD); com dataAte, substitui mes/ano" },
            "dataAte": { "type": "string", "description": "Data até" },
            "pagina": { "type": "integer", "description": "Página (a partir de 1, padrão 1)" },
            "limite": { "type": "integer", "description": "Registros por página (1-1000, padrão 30)" }
          },
          "required": []
        }
        """;

    public async Task<string> ExecuteAsync(string inputJson, ToolContext context, CancellationToken cancellationToken)
    {
        var args = ArgumentosFerramenta.De(inputJson, DataReferencia.Hoje(clock));
        var (mes, ano) = args.MesAno(DataReferencia.Hoje(clock));
        var tipoStr = args.Texto("tipo");
        var limite = Math.Min(args.Inteiro("limite", 1) ?? 30, LeituraLancamentosAgente.LimiteMaximoPagina);
        var pagina = args.Inteiro("pagina", 1) ?? 1;
        var busca = args.Texto("busca");

        Guid? contaBancariaId = args.Id("contaBancariaId");
        TipoMovimentacao? tipo = tipoStr?.ToLowerInvariant() switch
        {
            "entrada" => TipoMovimentacao.Entrada,
            "saida" or "saída" => TipoMovimentacao.Saida,
            _ => null
        };
        if (tipoStr is not null && tipo is null)
            throw ValidationExceptionFactory.Create("tipo", $"'{tipoStr}' não é um tipo válido. Use: entrada ou saida.");

        var inicio = args.Data("dataDe") ?? new DateOnly(ano, mes, 1);
        var fim = args.Data("dataAte") ?? inicio.AddMonths(1).AddDays(-1);
        if (args.Data("dataDe") is not null && args.Data("dataAte") is null)
            fim = DateOnly.MaxValue;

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

        if (busca is not null)
            query = query.Where(x => x.m.Observacao != null && x.m.Observacao.Contains(busca));

        var total = await query.CountAsync(cancellationToken);

        var movimentacoes = await (
            from x in query
            join cb in db.ContasBancarias.AsNoTracking() on x.m.ContaBancariaId equals cb.Id into cbGroup
            from cb in cbGroup.DefaultIfEmpty()
            orderby x.m.DataMovimentacao descending, x.m.Id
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
        ).Skip((pagina - 1) * limite).Take(limite).ToListAsync(cancellationToken);

        var totalEntradas = await query
            .Where(x => x.m.Tipo == TipoMovimentacao.Entrada)
            .SumAsync(x => x.m.Valor, cancellationToken);

        var totalSaidas = await query
            .Where(x => x.m.Tipo == TipoMovimentacao.Saida)
            .SumAsync(x => x.m.Valor, cancellationToken);

        return JsonSerializer.Serialize(new
        {
            periodo = $"{inicio:dd/MM/yyyy} a {(fim == DateOnly.MaxValue ? "…" : fim.ToString("dd/MM/yyyy"))}",
            totalRegistros = total,
            exibindo = movimentacoes.Count,
            pagina,
            limite,
            totalPaginas = total == 0 ? 0 : (int)Math.Ceiling(total / (double)limite),
            temProximaPagina = pagina * limite < total,
            totalEntradas,
            totalSaidas,
            saldoPeriodo = totalEntradas - totalSaidas,
            movimentacoes
        });
    }
}
