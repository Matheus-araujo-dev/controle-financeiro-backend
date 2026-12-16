using System.Text.Json;
using System.Text.Json.Nodes;
using ControleFinanceiro.Application.Common.Exceptions;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.Financeiro.Reembolsos;
using ControleFinanceiro.Application.FinanceAI.Agente;
using ControleFinanceiro.Contracts.Financeiro.Reembolsos;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Application.FinanceAI.Tools;

/// <summary>
/// Reembolso recorrente pelo MCP, com os mesmos serviços da tela: "aplicar_na_recorrencia" (backfill de um
/// reembolso avulso para toda a recorrência da despesa) e "editar" (só esta ocorrência ou esta e as futuras em
/// aberto, com o mesmo resumo da prévia da tela).
/// </summary>
public sealed class GerenciarReembolsoRecorrenteTool(IReembolsoAppService reembolsos, IAppDbContext db)
    : IFinanceTool, IFerramentaComSimulacaoPrevia
{
    public string Name => "gerenciar_reembolso_recorrente";

    public string Description =>
        "Reembolso recorrente (ligado a uma despesa recorrente). acao='aplicar_na_recorrencia': liga um reembolso avulso de uma " +
        "ocorrência à recorrência da despesa e gera os reembolsos que faltam nas ocorrências seguintes (mesmo pagador, recebedor, " +
        "forma, valor, categoria e dia de vencimento); idempotente, não duplica. acao='editar': muda valor, pagador, recebedor, " +
        "forma, categoria ou dia de vencimento a partir de uma conta do reembolso; pergunte ao usuário o escopo: " +
        "'SoEsta' (só esta ocorrência) ou 'EstaEFuturas' (esta e as futuras em aberto, e o modelo da recorrência). Liquidados nunca mudam; " +
        "futuras editadas individualmente são sobrescritas. Informe grupoReembolsoId ou lancamentoId (qualquer conta do reembolso ou a despesa).";

    public string InputSchema => """
        {
          "type": "object",
          "properties": {
            "acao":             { "type": "string", "enum": ["aplicar_na_recorrencia", "editar"] },
            "grupoReembolsoId": { "type": "string", "description": "ID do grupo do reembolso (vem no detalhe do lançamento)" },
            "lancamentoId":     { "type": "string", "description": "ID de qualquer conta do reembolso ou da despesa de origem, se não souber o grupo" },
            "contaReceberId":   { "type": "string", "description": "editar: conta a receber do reembolso a partir da qual editar (padrão: lancamentoId)" },
            "escopo":           { "type": "string", "enum": ["SoEsta", "EstaEFuturas"], "description": "editar: só esta ocorrência ou esta e as futuras em aberto" },
            "valor":            { "type": "number", "description": "editar: valor novo de cada conta do reembolso" },
            "pagadorId":        { "type": "string", "description": "editar: novo pagador (GUID)" },
            "recebedorId":      { "type": "string", "description": "editar: novo recebedor (GUID)" },
            "formaPagamentoId": { "type": "string", "description": "editar: nova forma de pagamento (GUID)" },
            "contaGerencialId": { "type": "string", "description": "editar: nova categoria de receita (GUID)" },
            "diaVencimento":    { "type": "integer", "description": "editar: novo dia de vencimento (1–31; meses curtos usam o último dia)" }
          },
          "required": ["acao"]
        }
        """;

    public async Task<string> ExecuteAsync(string inputJson, ToolContext context, CancellationToken cancellationToken)
    {
        var input = JsonNode.Parse(inputJson);
        var acao = Texto(input, "acao");
        try
        {
            var grupo = await ResolverGrupoAsync(input, cancellationToken);
            if (grupo is null)
                return Erro("Informe grupoReembolsoId ou lancamentoId de uma conta do reembolso.");

            if (acao == "aplicar_na_recorrencia")
            {
                var r = await reembolsos.AplicarNaRecorrenciaAsync(grupo.Value, cancellationToken);
                if (r is null) return Erro("Reembolso não encontrado.");
                var futuras = r.ContasReceber.Count(c => c.StatusContaId == Domain.Financeiro.StatusConta.FuturoId);
                var periodo = r.ContasReceber.Count == 0
                    ? "nenhum reembolso faltando (já estava completo)"
                    : $"{r.ContasReceber.Count} reembolso(s) gerado(s) de {r.ContasReceber.Min(c => c.DataVencimento):MM/yyyy} a {r.ContasReceber.Max(c => c.DataVencimento):MM/yyyy}, {r.ContasReceber.Count - futuras} Pendente e {futuras} Futuro";
                var previa = $"Aplicar o reembolso a toda a recorrência da despesa: {periodo}; as próximas ocorrências ganham o reembolso automaticamente.";
                return JsonSerializer.Serialize(new
                {
                    sucesso = true,
                    grupoReembolsoId = r.GrupoReembolsoId,
                    regraRecorrenciaId = r.RegraRecorrenciaId,
                    totalContasGeradas = r.ContasReceber.Count,
                    contasReceber = r.ContasReceber.Select(c => new
                    {
                        id = c.Id, valor = c.ValorLiquido, vencimento = c.DataVencimento.ToString("yyyy-MM-dd"),
                        pagador = c.PagadorNome, recebedor = c.RecebedorNome,
                        status = c.StatusContaId == Domain.Financeiro.StatusConta.FuturoId ? "Futuro" : "Pendente"
                    }),
                    dados = new { previaConfirmacao = previa },
                    mensagem = previa
                });
            }

            if (acao == "editar")
            {
                var contaTexto = Texto(input, "contaReceberId") ?? Texto(input, "lancamentoId");
                if (!Guid.TryParse(contaTexto, out var contaId))
                    return Erro("Informe contaReceberId (a conta do reembolso a partir da qual editar).");
                var escopo = Texto(input, "escopo");
                if (escopo is null)
                    return Erro("Pergunte ao usuário o escopo: 'SoEsta' (só esta ocorrência) ou 'EstaEFuturas' (esta e as futuras em aberto).");
                var request = new PropagarReembolsoRecorrenteRequest(
                    contaId, escopo,
                    input?["valor"]?.GetValue<decimal>(),
                    GuidDe(input, "pagadorId"), GuidDe(input, "recebedorId"), GuidDe(input, "formaPagamentoId"),
                    GuidDe(input, "contaGerencialId"), input?["diaVencimento"]?.GetValue<int>());
                var r = await reembolsos.PropagarAsync(grupo.Value, request, cancellationToken);
                // O resumo é o da prévia da tela (POST /reembolsos/{grupo}/recorrencia/previa).
                var previa = ReembolsoAppService.MontarResumoPropagacao(r.Escopo, r.Itens, r.LiquidadasIgnoradas, aplicada: false);
                return JsonSerializer.Serialize(new
                {
                    sucesso = true,
                    grupoReembolsoId = r.GrupoReembolsoId,
                    escopo = r.Escopo,
                    totalAlteradas = r.TotalAlteradas,
                    liquidadasIgnoradas = r.LiquidadasIgnoradas,
                    itens = r.Itens,
                    dados = new { previaConfirmacao = previa },
                    mensagem = r.Resumo
                });
            }

            return Erro("acao deve ser 'aplicar_na_recorrencia' ou 'editar'.");
        }
        catch (ApplicationValidationException ex)
        {
            return Erro(string.Join(" ", ex.Errors.SelectMany(e => e.Value)));
        }
        catch (Exception ex) when (ex is InvalidOperationException or FormatException)
        {
            return Erro(ex.Message);
        }
    }

    private async Task<Guid?> ResolverGrupoAsync(JsonNode? input, CancellationToken ct)
    {
        if (Guid.TryParse(Texto(input, "grupoReembolsoId"), out var grupo)) return grupo;
        if (!Guid.TryParse(Texto(input, "lancamentoId") ?? Texto(input, "contaReceberId"), out var id)) return null;
        return await db.ContasReceber.AsNoTracking().Where(x => x.Id == id).Select(x => x.GrupoReembolsoId).FirstOrDefaultAsync(ct)
               ?? await db.ContasPagar.AsNoTracking().Where(x => x.Id == id).Select(x => x.GrupoReembolsoId).FirstOrDefaultAsync(ct);
    }

    private static string? Texto(JsonNode? input, string campo) =>
        input?[campo] is JsonValue v && v.TryGetValue<string>(out var s) && !string.IsNullOrWhiteSpace(s) ? s.Trim() : null;

    private static Guid? GuidDe(JsonNode? input, string campo) =>
        Texto(input, campo) is { } s
            ? (Guid.TryParse(s, out var g) ? g : throw new FormatException($"{campo} deve ser um GUID válido."))
            : null;

    private static string Erro(string mensagem) => JsonSerializer.Serialize(new { erro = mensagem });
}
