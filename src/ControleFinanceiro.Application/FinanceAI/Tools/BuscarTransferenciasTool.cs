using System.Text.Json;
using System.Text.Json.Nodes;
using ControleFinanceiro.Application.Common.Persistence;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Application.FinanceAI.Tools;

public sealed class BuscarTransferenciasTool(IAppDbContext db) : IFinanceTool
{
    public string Name => "buscar_transferencias";
    public string Description => "Lista transferências entre contas bancárias. Pode filtrar por período, conta específica, busca na descrição ou incluir canceladas, com paginação (pagina/limite até 1000).";
    public string InputSchema => """
        {
          "type": "object",
          "properties": {
            "dataInicio":         { "type": "string", "description": "Data inicial YYYY-MM-DD (opcional)" },
            "dataFim":            { "type": "string", "description": "Data final YYYY-MM-DD (opcional)" },
            "contaBancariaId":    { "type": "string", "description": "Filtra por conta (origem ou destino). Opcional." },
            "incluirCanceladas":  { "type": "boolean", "description": "Incluir canceladas (padrão false)" },
            "busca":              { "type": "string",  "description": "Busca parcial na descrição" },
            "pagina":             { "type": "integer", "description": "Página (a partir de 1, padrão 1)" },
            "limite":             { "type": "integer", "description": "Registros por página (1-1000, padrão 50)" }
          }
        }
        """;

    public async Task<string> ExecuteAsync(string inputJson, ToolContext context, CancellationToken cancellationToken)
    {
        var input = JsonNode.Parse(inputJson);
        var dataInicioStr = input?["dataInicio"]?.GetValue<string>();
        var dataFimStr = input?["dataFim"]?.GetValue<string>();
        var contaBancariaIdStr = input?["contaBancariaId"]?.GetValue<string>();
        var incluirCanceladas = input?["incluirCanceladas"]?.GetValue<bool>() ?? false;
        var busca = input?["busca"]?.GetValue<string>();
        var pagina = Math.Max(input?["pagina"]?.GetValue<int>() ?? 1, 1);
        var limite = Math.Clamp(input?["limite"]?.GetValue<int>() ?? 50, 1, LeituraLancamentosAgente.LimiteMaximoPagina);

        var query = db.Transferencias.AsNoTracking().AsQueryable();

        if (!incluirCanceladas)
            query = query.Where(t => !t.Cancelada);

        if (DateOnly.TryParse(dataInicioStr, out var dataInicio))
            query = query.Where(t => t.DataTransferencia >= dataInicio);

        if (DateOnly.TryParse(dataFimStr, out var dataFim))
            query = query.Where(t => t.DataTransferencia <= dataFim);

        if (Guid.TryParse(contaBancariaIdStr, out var contaBancariaId))
            query = query.Where(t => t.ContaBancariaOrigemId == contaBancariaId || t.ContaBancariaDestinoId == contaBancariaId);

        if (!string.IsNullOrWhiteSpace(busca))
            query = query.Where(t => t.Descricao != null && t.Descricao.Contains(busca));

        var total = await query.CountAsync(cancellationToken);
        var totalTransferido = await query.Where(t => !t.Cancelada).SumAsync(t => (decimal?)t.Valor, cancellationToken) ?? 0m;
        var contasDict = await db.ContasBancarias
            .AsNoTracking()
            .Select(c => new { c.Id, c.Nome })
            .ToDictionaryAsync(c => c.Id, c => c.Nome, cancellationToken);

        var transferencias = await query
            .OrderByDescending(t => t.DataTransferencia)
            .ThenBy(t => t.Id)
            .Skip((pagina - 1) * limite)
            .Take(limite)
            .ToListAsync(cancellationToken);

        var resultado = transferencias.Select(t => new
        {
            id = t.Id,
            contaOrigem = contasDict.GetValueOrDefault(t.ContaBancariaOrigemId, "Desconhecida"),
            contaDestino = contasDict.GetValueOrDefault(t.ContaBancariaDestinoId, "Desconhecida"),
            valor = t.Valor,
            dataTransferencia = t.DataTransferencia.ToString("dd/MM/yyyy"),
            descricao = t.Descricao,
            cancelada = t.Cancelada
        }).ToList();

        return JsonSerializer.Serialize(new
        {
            total,
            exibindo = resultado.Count,
            pagina,
            limite,
            totalPaginas = total == 0 ? 0 : (int)Math.Ceiling(total / (double)limite),
            temProximaPagina = pagina * limite < total,
            totalTransferido,
            transferencias = resultado
        });
    }
}
