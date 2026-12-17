using ControleFinanceiro.Application.FinanceAI.Agente;
using ControleFinanceiro.Application.Financeiro.Planos;
using ControleFinanceiro.Contracts.Financeiro.Planos;
using ControleFinanceiro.SharedKernel.Abstractions;

namespace ControleFinanceiro.Application.FinanceAI.Tools;

/// <summary>
/// Mesma listagem da tela Planos e do card do Dashboard (GET /planos): <see cref="PlanoAppService.ListarAsync"/>.
/// Padrão = cancelado=false, como o dashboard: planos concluídos aparecem.
/// </summary>
public sealed class BuscarPlanosTool(PlanoAppService planos, IClock clock) : IFinanceTool
{
    public string Name => "buscar_planos";
    public string Description => "Lista os planos de acumulação/poupança com os mesmos filtros da tela Planos (busca, conta caixa, cancelado). Padrão igual ao card do dashboard: não cancelados (concluídos aparecem). Mostra valor mensal, parcelas pagas, acumulado e progresso.";
    public string InputSchema => """
        {
          "type": "object",
          "properties": {
            "cancelado": { "type": "boolean", "description": "false = não cancelados (padrão, igual ao dashboard), true = só cancelados. Use incluirCancelados para todos" },
            "incluirCancelados": { "type": "boolean", "description": "Se true, ignora o filtro de cancelado e lista todos (como a tela Planos sem filtro)" },
            "busca": { "type": "string", "description": "Texto no nome do plano" },
            "contaBancariaCaixaId": { "type": "string", "description": "ID da conta bancária caixa do plano" }
          }
        }
        """;

    public async Task<string> ExecuteAsync(string inputJson, ToolContext context, CancellationToken cancellationToken)
    {
        var args = ArgumentosFerramenta.De(inputJson, DataReferencia.Hoje(clock));
        bool? cancelado = args.Booleano("incluirCancelados") == true ? null : args.Booleano("cancelado") ?? false;

        var itens = new List<PlanoResumoResponse>();
        for (var page = 1; ; page++)
        {
            var resposta = await planos.ListarAsync(new PlanoListQuery(page, 100, args.Texto("busca"), cancelado,
                ContaBancariaCaixaId: args.Id("contaBancariaCaixaId")), cancellationToken);
            itens.AddRange(resposta.Items);
            if (page >= resposta.TotalPages) break;
        }

        return AgenteJson.Serializar(new
        {
            total = itens.Count,
            totalAcumuladoGeral = itens.Sum(p => p.TotalAcumulado),
            planos = itens.Select(p => new
            {
                id = p.Id,
                nome = p.Nome,
                descricao = p.Descricao,
                valorMensal = p.ValorMensal,
                numParcelas = p.NumParcelas,
                parcelasPagas = p.ParcelasPagas,
                totalAcumulado = p.TotalAcumulado,
                totalRetirado = p.TotalRetirado,
                valorTotal = p.ValorTotal,
                contaBancariaCaixa = p.ContaBancariaNome,
                status = p.Cancelado ? "Cancelado" : p.Concluido ? "Concluído" : "Em andamento",
                progressoPercent = p.NumParcelas > 0 ? decimal.Round((decimal)p.ParcelasPagas / p.NumParcelas * 100, 1) : 0m
            })
        });
    }
}
