using System.Text.Json.Nodes;
using ControleFinanceiro.Application.Auditoria;
using ControleFinanceiro.Application.FinanceAI.Agente;
using ControleFinanceiro.Application.FinanceAI.Agente.Referencias;
using ControleFinanceiro.SharedKernel.Common;

namespace ControleFinanceiro.Application.FinanceAI.Tools;

/// <summary>Consulta geral da auditoria da família (só administrador), paginada, mais recente primeiro.</summary>
public sealed class BuscarAuditoriaTool(AuditoriaQueryService auditoria) : IFinanceTool
{
    public string Name => "buscar_auditoria";

    public string Description =>
        "Auditoria da família (somente administrador): lista alterações de todos os registros, mais recentes primeiro, com filtros de " +
        "período, autor (nome do membro ou da API key), origem (Tela, Mcp, Assistente, Integracao, ImportacaoFatura, ImportacaoWhatsapp, " +
        "Recorrencia, Sistema), tipo de registro e ação (criacao, edicao, exclusao). Paginada (pagina/limite até 100).";

    public string InputSchema => $$"""
        {
          "type": "object",
          "properties": {
            "tipo":       { "type": "string", "enum": [{{string.Join(", ", CatalogoAuditoria.Tipos.Select(t => $"\"{t.Slug}\""))}}], "description": "Tipo do registro (opcional)" },
            "dataInicio": { "type": "string", "description": "Data inicial YYYY-MM-DD (opcional)" },
            "dataFim":    { "type": "string", "description": "Data final YYYY-MM-DD, inclusiva (opcional)" },
            "autor":      { "type": "string", "description": "Nome ou id do membro/API key (opcional)" },
            "origem":     { "type": "string", "enum": [{{string.Join(", ", OrigemAuditoria.Rotulos.Keys.Select(k => $"\"{k}\""))}}], "description": "Canal (opcional)" },
            "acao":       { "type": "string", "enum": ["criacao", "edicao", "exclusao"], "description": "Ação (opcional)" },
            "pagina":     { "type": "integer", "description": "Página (a partir de 1)" },
            "limite":     { "type": "integer", "description": "Registros por página (1-100, padrão 25)" }
          }
        }
        """;

    public async Task<string> ExecuteAsync(string inputJson, ToolContext context, CancellationToken cancellationToken)
    {
        // Leitura, mas só para administrador: espelha o [ApenasAdministrador] de GET /api/v1/auditoria.
        // Fica fora de FerramentasApenasAdministrador porque aquela lista é de escrita.
        if (context.Papel != Domain.Identidade.PapelFamilia.Administrador)
        {
            return ErroFerramenta.Criar(CodigoErroFerramenta.Permissao,
                "A auditoria geral é restrita aos administradores da família. Use buscar_historico para um registro específico.");
        }

        var input = JsonNode.Parse(inputJson);
        string? Texto(string nome) => input?[nome]?.GetValue<string>() is { Length: > 0 } v ? v.Trim() : null;

        DateOnly? de = DateOnly.TryParse(Texto("dataInicio"), out var d1) ? d1 : null;
        DateOnly? ate = DateOnly.TryParse(Texto("dataFim"), out var d2) ? d2 : null;

        Guid? autorId = null;
        if (Texto("autor") is { } autor)
        {
            if (Guid.TryParse(autor, out var id))
            {
                autorId = id;
            }
            else
            {
                var opcoes = await auditoria.ObterOpcoesAsync(cancellationToken);
                var normalizado = CorrespondenciaTexto.Normalizar(autor);
                var candidatos = opcoes.Autores.Where(a => CorrespondenciaTexto.Normalizar(a.Nome).Contains(normalizado, StringComparison.Ordinal)).ToList();
                if (candidatos.Count != 1)
                {
                    return ErroFerramenta.Criar(
                        candidatos.Count == 0 ? CodigoErroFerramenta.ReferenciaNaoEncontrada : CodigoErroFerramenta.ReferenciaAmbigua,
                        $"Autor \"{autor}\" {(candidatos.Count == 0 ? "não encontrado" : "ambíguo")}.", "autor",
                        (candidatos.Count == 0 ? opcoes.Autores : candidatos).Select(a => new OpcaoSugerida(a.Id.ToString(), a.Nome, a.Tipo)).ToList());
                }

                autorId = candidatos[0].Id;
            }
        }

        var pagina = Math.Max(input?["pagina"]?.GetValue<int>() ?? 1, 1);
        var limite = Math.Clamp(input?["limite"]?.GetValue<int>() ?? 25, 1, AuditoriaQueryService.TamanhoMaximoPagina);

        var resultado = await auditoria.ConsultarAsync(
            new ConsultaAuditoria(Texto("tipo"), de, ate, autorId, Texto("origem"), Texto("acao"), pagina, limite),
            cancellationToken);

        return AgenteJson.Serializar(new
        {
            total = resultado.TotalItems,
            pagina = resultado.Page,
            limite = resultado.PageSize,
            totalPaginas = resultado.TotalPages,
            temProximaPagina = resultado.Page < resultado.TotalPages,
            entradas = resultado.Items.Select(BuscarHistoricoTool.Resumo).ToList()
        });
    }
}
