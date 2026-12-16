using System.Text.Json;
using System.Text.Json.Nodes;
using ControleFinanceiro.Application.Conciliacao;

namespace ControleFinanceiro.Application.FinanceAI.Tools;

/// <summary>
/// Lista as movimentações que podem ser vinculadas a um item do extrato — a mesma lista do botão
/// "Escolher movimentação" da tela (<see cref="ConciliacaoAppService.ListarCandidatosAsync"/>).
/// </summary>
public sealed class ListarCandidatosConciliacaoBancariaTool(ConciliacaoAppService conciliacao) : IFinanceTool
{
    public string Name => "listar_candidatos_conciliacao_bancaria";

    public string Description =>
        "Lista as movimentações que podem ser vinculadas a um item de conciliação bancária, como o botão \"Escolher movimentação\" " +
        "da tela: mesma conta do extrato, mesmo sentido (débito = saída, crédito = entrada), data até 3 dias antes ou depois do item, " +
        "não canceladas e não vinculadas a outro item. Ordena pela proximidade de valor e data. Use o id escolhido em " +
        "gerenciar_item_conciliacao_bancaria (acao=conciliar, movimentacaoId).";

    public string InputSchema => """
        {
          "type": "object",
          "properties": {
            "conciliacaoId": { "type": "string", "description": "ID da conciliação bancária (GUID)" },
            "itemId":        { "type": "string", "description": "ID do item do extrato (GUID)" }
          },
          "required": ["conciliacaoId", "itemId"]
        }
        """;

    public async Task<string> ExecuteAsync(string inputJson, ToolContext context, CancellationToken cancellationToken)
    {
        var input = JsonNode.Parse(inputJson);
        if (!Guid.TryParse(input?["conciliacaoId"]?.GetValue<string>(), out var conciliacaoId))
            return JsonSerializer.Serialize(new { erro = "conciliacaoId é obrigatório e deve ser um GUID válido." });
        if (!Guid.TryParse(input?["itemId"]?.GetValue<string>(), out var itemId))
            return JsonSerializer.Serialize(new { erro = "itemId é obrigatório e deve ser um GUID válido." });

        var candidatos = await conciliacao.ListarCandidatosAsync(conciliacaoId, itemId, cancellationToken);
        if (candidatos is null)
            return JsonSerializer.Serialize(new { erro = "Conciliação ou item não encontrado." });

        return JsonSerializer.Serialize(new
        {
            total = candidatos.Count,
            janelaDias = ConciliacaoAppService.JanelaDiasCandidatos,
            candidatos = candidatos.Select(m => new
            {
                id = m.Id,
                data = m.Data.ToString("yyyy-MM-dd"),
                valor = m.Valor,
                tipo = m.Tipo,
                descricao = m.Descricao,
                status = m.StatusNome
            }),
            mensagem = candidatos.Count == 0
                ? "Nenhuma movimentação compatível. Crie o lançamento (acao=criar_lancamento) ou ignore o item."
                : null
        });
    }
}
