using System.Text.Json.Nodes;
using ControleFinanceiro.Application.Common.Lote;
using ControleFinanceiro.Application.FinanceAI.Tools;

namespace ControleFinanceiro.Application.FinanceAI.Agente;

/// <summary>
/// Ferramentas de escrita que aceitam lote: além da chamada de um item (inalterada), recebem
/// <c>itens</c> (até 500, cada um com o mesmo schema da chamada individual, ações misturadas) e
/// <c>atomico</c>. Uma confirmação só para o lote inteiro (ver <see cref="ExecutorFerramentas"/>).
/// </summary>
public static class FerramentasComLote
{
    public const string CampoItens = "itens";
    public const string CampoAtomico = "atomico";

    private static readonly HashSet<string> Nomes = new(StringComparer.Ordinal)
    {
        "gerenciar_pessoa",
        "gerenciar_categoria",
        "gerenciar_recorrencia",
        "criar_lancamento",
        "criar_recebimento",
        "alterar_lancamento",
        "liquidar_lancamento",
        "cancelar_lancamento",
        "excluir_lancamento",
        "gerenciar_fatura",
        "restaurar_da_lixeira"
    };

    public static bool Contem(string nomeFerramenta) => Nomes.Contains(nomeFerramenta);

    public static readonly string Descricao =
        $" LOTE: para vários registros de uma vez envie \"itens\" (até {ExecutorLote.MaximoItens}), cada item com os mesmos campos da " +
        "chamada individual (pode misturar ações); \"atomico\": true grava tudo ou nada (padrão: cada item independente). " +
        "A primeira chamada simula cada item e devolve a prévia (ok/recusado + motivo) e um único código para o lote inteiro.";

    /// <summary>Acrescenta "itens" e "atomico" ao schema e tira o "required" do topo (no lote, ele vale por item).</summary>
    public static void AplicarNoSchema(JsonObject esquema, JsonObject propriedadesItem, JsonArray? obrigatoriosItem)
    {
        var itemSchema = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = propriedadesItem.DeepClone()
        };
        if (obrigatoriosItem is { Count: > 0 })
            itemSchema["required"] = obrigatoriosItem.DeepClone();

        var propriedades = (JsonObject)esquema["properties"]!;
        propriedades[CampoItens] = new JsonObject
        {
            ["type"] = "array",
            ["maxItems"] = ExecutorLote.MaximoItens,
            ["description"] = "Lote: lista de itens, cada um com os mesmos campos da chamada individual. Com \"itens\", não envie campos de item no topo.",
            ["items"] = itemSchema
        };
        propriedades[CampoAtomico] = new JsonObject
        {
            ["type"] = "boolean",
            ["description"] = "Lote: true = tudo ou nada; padrão false (cada item independente; um item recusado não impede os outros)."
        };
        esquema.Remove("required");
    }
}
