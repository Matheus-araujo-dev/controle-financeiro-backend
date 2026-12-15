using System.Text.Json.Nodes;
using ControleFinanceiro.Application.Auditoria;
using ControleFinanceiro.Application.FinanceAI.Agente;
using ControleFinanceiro.Application.FinanceAI.Agente.Referencias;
using ControleFinanceiro.Contracts.Auditoria;

namespace ControleFinanceiro.Application.FinanceAI.Tools;

/// <summary>Histórico (trilha de auditoria) de um registro: quem alterou, quando, por onde e o que mudou.</summary>
public sealed class BuscarHistoricoTool(AuditoriaQueryService auditoria, IReferenciaResolver referencias) : IFinanceTool
{
    private static readonly IReadOnlyDictionary<string, TipoReferencia> TiposComNome = new Dictionary<string, TipoReferencia>(StringComparer.OrdinalIgnoreCase)
    {
        ["pessoas"] = TipoReferencia.Pessoa,
        ["contas-gerenciais"] = TipoReferencia.Categoria,
        ["cartoes"] = TipoReferencia.Cartao,
        ["contas-bancarias"] = TipoReferencia.ContaBancaria,
        ["formas-pagamento"] = TipoReferencia.FormaPagamento
    };

    public string Name => "buscar_historico";

    public string Description =>
        "Histórico de alterações de um registro (mais recente primeiro): ação, quem fez (membro, API key, recorrência automática, sistema), " +
        "origem (tela, MCP, importação de fatura/WhatsApp…) e cada campo alterado como antes → depois. Tipos: " +
        string.Join(", ", CatalogoAuditoria.Tipos.Select(t => t.Slug)) +
        ". Informe o id (de buscar_detalhe, listas etc.); para pessoas, categorias, cartões, contas bancárias e formas de pagamento o nome também serve.";

    public string InputSchema => $$"""
        {
          "type": "object",
          "properties": {
            "tipo":   { "type": "string", "enum": [{{string.Join(", ", CatalogoAuditoria.Tipos.Select(t => $"\"{t.Slug}\""))}}], "description": "Tipo do registro" },
            "id":     { "type": "string", "description": "Id do registro (ou nome, para cadastros)" },
            "limite": { "type": "integer", "description": "Máximo de entradas (1-100, padrão 30)" }
          },
          "required": ["tipo", "id"]
        }
        """;

    public async Task<string> ExecuteAsync(string inputJson, ToolContext context, CancellationToken cancellationToken)
    {
        var input = JsonNode.Parse(inputJson);
        var tipo = input?["tipo"]?.GetValue<string>();
        var termo = input?["id"]?.GetValue<string>()?.Trim();
        var limite = Math.Clamp(input?["limite"]?.GetValue<int>() ?? 30, 1, 100);

        var definicao = CatalogoAuditoria.ObterPorSlug(tipo);
        if (definicao is null)
        {
            return ErroFerramenta.Criar(CodigoErroFerramenta.EntradaInvalida, "Tipo inválido.", "tipo",
                CatalogoAuditoria.Tipos.Select(t => new OpcaoSugerida(t.Slug, t.Rotulo)).ToList());
        }

        if (string.IsNullOrWhiteSpace(termo))
            return ErroFerramenta.Criar(CodigoErroFerramenta.EntradaInvalida, "Informe o id do registro.", "id");

        if (!Guid.TryParse(termo, out var id))
        {
            if (!TiposComNome.TryGetValue(definicao.Slug, out var tipoReferencia))
            {
                return ErroFerramenta.Criar(CodigoErroFerramenta.EntradaInvalida,
                    $"Para {definicao.Rotulo.ToLowerInvariant()} informe o id do registro.", "id",
                    proximoPasso: "Busque o registro (ex.: buscar_contas_a_pagar) e use o id retornado.");
            }

            var resolucao = await referencias.ResolverAsync(tipoReferencia, termo, cancellationToken, permitirInativo: true);
            if (resolucao.Status != StatusResolucao.Resolvida || resolucao.Item is null)
            {
                return ErroFerramenta.Criar(
                    resolucao.Status == StatusResolucao.Ambigua ? CodigoErroFerramenta.ReferenciaAmbigua : CodigoErroFerramenta.ReferenciaNaoEncontrada,
                    $"Não encontrei {definicao.Rotulo.ToLowerInvariant()} \"{termo}\".", "id",
                    resolucao.Candidatos.Select(c => c.ComoOpcao()).ToList());
            }

            id = resolucao.Item.Id;
        }

        var historico = await auditoria.ObterHistoricoAsync(definicao.Slug, id, cancellationToken);
        return AgenteJson.Serializar(new
        {
            tipo = definicao.Rotulo,
            registro = historico.FirstOrDefault()?.EntidadeDescricao,
            total = historico.Count,
            exibindo = Math.Min(limite, historico.Count),
            historico = historico.Take(limite).Select(Resumo).ToList()
        });
    }

    internal static object Resumo(AuditoriaEntradaResponse e) => new
    {
        quando = e.OcorreuEmUtc,
        tipo = e.TipoEntidadeRotulo,
        registro = e.EntidadeDescricao,
        registroId = e.EntidadeId,
        excluido = e.EntidadeExcluida,
        acao = e.Acao,
        autor = e.RealizadoPor,
        origem = e.OrigemRotulo,
        alteracoes = e.Alteracoes.Select(a => $"{a.Campo}: {a.Antes ?? "—"} → {a.Depois ?? "—"}").ToList()
    };
}
