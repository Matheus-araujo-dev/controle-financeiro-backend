using System.Text.Json;
using System.Text.Json.Nodes;
using ControleFinanceiro.Application.Financeiro.Transferencias;
using ControleFinanceiro.Contracts.Financeiro.Transferencias;

namespace ControleFinanceiro.Application.FinanceAI.Tools;

public sealed class BuscarTransferenciasTool(TransferenciaAppService transferencias) : IFinanceTool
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
            "contaOrigemId":      { "type": "string", "description": "Só transferências que saem desta conta" },
            "contaDestinoId":     { "type": "string", "description": "Só transferências que entram nesta conta" },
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
        Guid? origemId = Guid.TryParse(input?["contaOrigemId"]?.GetValue<string>(), out var o) ? o : null;
        Guid? destinoId = Guid.TryParse(input?["contaDestinoId"]?.GetValue<string>(), out var d) ? d : null;
        var pagina = Math.Max(input?["pagina"]?.GetValue<int>() ?? 1, 1);
        var limite = Math.Clamp(input?["limite"]?.GetValue<int>() ?? 50, 1, LeituraLancamentosAgente.LimiteMaximoPagina);

        // Mesma listagem da tela/API (TransferenciaAppService), com o total do filtro inteiro.
        var r = await transferencias.ListarAsync(new TransferenciaListQuery(
            Page: pagina,
            PageSize: limite,
            ContaBancariaOrigemId: origemId,
            ContaBancariaDestinoId: destinoId,
            DataInicial: DateOnly.TryParse(dataInicioStr, out var dataInicio) ? dataInicio : null,
            DataFinal: DateOnly.TryParse(dataFimStr, out var dataFim) ? dataFim : null,
            Cancelada: incluirCanceladas ? null : false,
            ContaBancariaId: Guid.TryParse(contaBancariaIdStr, out var contaBancariaId) ? contaBancariaId : null,
            Search: string.IsNullOrWhiteSpace(busca) ? null : busca), cancellationToken);

        var resultado = r.Items.Select(t => new
        {
            id = t.Id,
            contaOrigem = t.OrigemNome,
            contaDestino = t.DestinoNome,
            valor = t.Valor,
            dataTransferencia = t.DataTransferencia.ToString("dd/MM/yyyy"),
            descricao = t.Descricao,
            cancelada = t.Cancelada
        }).ToList();

        return JsonSerializer.Serialize(new
        {
            total = r.TotalItems,
            exibindo = resultado.Count,
            pagina = r.Page,
            limite = r.PageSize,
            totalPaginas = r.TotalPages,
            temProximaPagina = r.Page < r.TotalPages,
            totalTransferido = r.TotalTransferido,
            transferencias = resultado
        });
    }
}
