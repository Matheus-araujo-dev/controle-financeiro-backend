using System.Text.Json;
using System.Text.Json.Nodes;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.Conciliacao;
using ControleFinanceiro.Application.FinanceAI.Agente;
using ControleFinanceiro.Application.FinanceAI.Agente.Referencias;
using ControleFinanceiro.Contracts.Conciliacao;
using ControleFinanceiro.Contracts.Financeiro.Common;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Application.FinanceAI.Tools;

public sealed class GerenciarItemConciliacaoBancariaTool(
    ConciliacaoAppService conciliacao,
    LancamentoItemExtratoAppService lancamentos,
    IAppDbContext db,
    IReferenciaResolver referencias) : IFinanceTool, IFerramentaComSimulacaoPrevia
{
    public string Name => "gerenciar_item_conciliacao_bancaria";
    public string Description => "Concilia, ignora ou cria o lançamento de um item de conciliação bancária, como na tela. Para conciliar, vincule a uma movimentação existente (use a sugestão automática quando disponível). Para criar_lancamento (item sem movimentação): débito vira conta a pagar e crédito conta a receber, liquidadas na conta do extrato na data/valor do item, e o item já fica conciliado.";
    public string InputSchema => """
        {
          "type": "object",
          "properties": {
            "acao":            { "type": "string",  "enum": ["conciliar", "ignorar", "criar_lancamento"], "description": "Ação a executar" },
            "conciliacaoId":   { "type": "string",  "description": "ID da conciliação (GUID)" },
            "itemId":          { "type": "string",  "description": "ID do item a conciliar/ignorar (GUID)" },
            "movimentacaoId":  { "type": "string",  "description": "ID da movimentação para vincular (GUID, opcional para conciliar — se omitido, marca como conciliado sem vínculo)" },
            "descricao":       { "type": "string",  "description": "criar_lancamento: descrição do lançamento (padrão: descrição do item do extrato)" },
            "contraparteNome": { "type": "string",  "description": "criar_lancamento: recebedor (débito) ou pagador (crédito) do lançamento" },
            "formaPagamentoNome": { "type": "string", "description": "criar_lancamento: forma de pagamento (precisa gerar a liquidação na conta do extrato)" },
            "contaGerencialNome": { "type": "string", "description": "criar_lancamento: categoria (despesa no débito, receita no crédito)" },
            "rateios":         { "type": "array",   "description": "criar_lancamento: rateio por categoria somando o valor do item (alternativa a contaGerencialNome)", "items": { "type": "object", "properties": { "contaGerencialNome": { "type": "string" }, "valor": { "type": "number" } }, "required": ["contaGerencialNome", "valor"] } },
            "responsavelNome": { "type": "string",  "description": "criar_lancamento: responsável opcional" },
            "observacao":      { "type": "string",  "description": "criar_lancamento: observação opcional" }
          },
          "required": ["acao", "conciliacaoId", "itemId"]
        }
        """;

    public async Task<string> ExecuteAsync(string inputJson, ToolContext context, CancellationToken cancellationToken)
    {
        var input = JsonNode.Parse(inputJson);
        var acao = input?["acao"]?.GetValue<string>();

        if (!Guid.TryParse(input?["conciliacaoId"]?.GetValue<string>(), out var conciliacaoId))
            return JsonSerializer.Serialize(new { erro = "conciliacaoId é obrigatório e deve ser um GUID válido." });

        if (!Guid.TryParse(input?["itemId"]?.GetValue<string>(), out var itemId))
            return JsonSerializer.Serialize(new { erro = "itemId é obrigatório e deve ser um GUID válido." });

        try
        {
            return acao switch
            {
                "conciliar" => await ConciliarAsync(input!, conciliacaoId, itemId, cancellationToken),
                "ignorar" => await IgnorarAsync(conciliacaoId, itemId, cancellationToken),
                "criar_lancamento" => await CriarLancamentoAsync(input!, conciliacaoId, itemId, cancellationToken),
                _ => JsonSerializer.Serialize(new { erro = "Ação inválida. Use: conciliar, ignorar ou criar_lancamento." })
            };
        }
        catch (Exception ex) when (ex is InvalidOperationException
            or ControleFinanceiro.Application.Common.Exceptions.ApplicationValidationException)
        {
            return ErroFerramenta.Criar(CodigoErroFerramenta.RegraNegocio, ex.Message,
                proximoPasso: "Explique o problema ao usuário e ajuste os dados com ele antes de tentar de novo.");
        }
    }

    private async Task<string> ConciliarAsync(JsonNode input, Guid conciliacaoId, Guid itemId, CancellationToken ct)
    {
        Guid? movimentacaoId = null;
        if (Guid.TryParse(input["movimentacaoId"]?.GetValue<string>(), out var mid))
            movimentacaoId = mid;

        var request = new ConciliarItemRequest(movimentacaoId);
        var ok = await conciliacao.ConciliarItemAsync(conciliacaoId, itemId, request, ct);

        if (!ok)
            return JsonSerializer.Serialize(new { erro = "Conciliação ou item não encontrado." });

        return JsonSerializer.Serialize(new
        {
            sucesso = true,
            mensagem = movimentacaoId.HasValue
                ? "Item conciliado e vinculado à movimentação."
                : "Item marcado como conciliado (sem vínculo a movimentação)."
        });
    }

    private async Task<string> CriarLancamentoAsync(JsonNode input, Guid conciliacaoId, Guid itemId, CancellationToken ct)
    {
        var item = await db.ItensConciliacao.AsNoTracking()
            .Where(i => i.Id == itemId && i.ConciliacaoId == conciliacaoId)
            .Select(i => new { i.Valor, i.Descricao })
            .FirstOrDefaultAsync(ct);
        if (item is null)
            return JsonSerializer.Serialize(new { erro = "Conciliação ou item não encontrado." });

        var contraparteNome = LeitorOpcoesItemFatura.Texto(input as JsonObject, "contraparteNome");
        var formaNome = LeitorOpcoesItemFatura.Texto(input as JsonObject, "formaPagamentoNome");
        if (contraparteNome is null || formaNome is null)
            return JsonSerializer.Serialize(new { erro = "criar_lancamento exige contraparteNome e formaPagamentoNome." });

        var contraparte = await referencias.ResolverAsync(TipoReferencia.Pessoa, contraparteNome, ct);
        if (contraparte.Status != StatusResolucao.Resolvida || contraparte.Item is null)
            return JsonSerializer.Serialize(new { erro = LeitorOpcoesItemFatura.ErroResolucao("Contraparte", contraparteNome, contraparte) });
        var forma = await referencias.ResolverAsync(TipoReferencia.FormaPagamento, formaNome, ct);
        if (forma.Status != StatusResolucao.Resolvida || forma.Item is null)
            return JsonSerializer.Serialize(new { erro = LeitorOpcoesItemFatura.ErroResolucao("Forma de pagamento", formaNome, forma) });

        Guid? responsavelId = null;
        if (LeitorOpcoesItemFatura.Texto(input as JsonObject, "responsavelNome") is { } responsavelNome)
        {
            var responsavel = await referencias.ResolverAsync(TipoReferencia.Pessoa, responsavelNome, ct);
            if (responsavel.Status != StatusResolucao.Resolvida || responsavel.Item is null)
                return JsonSerializer.Serialize(new { erro = LeitorOpcoesItemFatura.ErroResolucao("Responsável", responsavelNome, responsavel) });
            responsavelId = responsavel.Item.Id;
        }

        // Categoria do tipo certo: débito = despesa, crédito = receita (como o diálogo da tela).
        var tipoCategoria = item.Valor < 0 ? TipoReferencia.CategoriaDespesa : TipoReferencia.CategoriaReceita;
        var valor = Math.Abs(item.Valor);
        IReadOnlyList<RateioRequest>? rateios = null;
        if (input["rateios"] is JsonArray lista && lista.Count > 0)
        {
            var lidos = new List<RateioRequest>();
            foreach (var no in lista)
            {
                var nome = LeitorOpcoesItemFatura.Texto(no as JsonObject, "contaGerencialNome");
                var valorRateio = no?["valor"]?.GetValue<decimal>();
                if (nome is null || valorRateio is null)
                    return JsonSerializer.Serialize(new { erro = "Cada rateio precisa de contaGerencialNome e valor." });
                var categoria = await referencias.ResolverAsync(tipoCategoria, nome, ct);
                if (categoria.Status != StatusResolucao.Resolvida || categoria.Item is null)
                    return JsonSerializer.Serialize(new { erro = LeitorOpcoesItemFatura.ErroResolucao("Conta gerencial", nome, categoria) });
                lidos.Add(new RateioRequest(categoria.Item.Id, valorRateio.Value));
            }
            if (lidos.Sum(r => r.Valor) != valor)
                return JsonSerializer.Serialize(new { erro = $"Os rateios devem fechar o valor do item ({valor:0.00})." });
            rateios = lidos;
        }
        else if (LeitorOpcoesItemFatura.Texto(input as JsonObject, "contaGerencialNome") is { } categoriaNome)
        {
            var categoria = await referencias.ResolverAsync(tipoCategoria, categoriaNome, ct);
            if (categoria.Status != StatusResolucao.Resolvida || categoria.Item is null)
                return JsonSerializer.Serialize(new { erro = LeitorOpcoesItemFatura.ErroResolucao("Conta gerencial", categoriaNome, categoria) });
            rateios = [new RateioRequest(categoria.Item.Id, valor)];
        }
        if (rateios is null)
            return JsonSerializer.Serialize(new { erro = "criar_lancamento exige contaGerencialNome ou rateios." });

        var descricao = LeitorOpcoesItemFatura.Texto(input as JsonObject, "descricao") ?? item.Descricao;
        var resultado = await lancamentos.CriarAsync(conciliacaoId, itemId, new CriarLancamentoItemExtratoRequest(
            descricao, contraparte.Item.Id, forma.Item.Id, rateios, responsavelId,
            LeitorOpcoesItemFatura.Texto(input as JsonObject, "observacao")), ct);
        if (resultado is null)
            return JsonSerializer.Serialize(new { erro = "Conciliação ou item não encontrado." });

        return JsonSerializer.Serialize(new
        {
            sucesso = true,
            mensagem = resultado.ContaPagarId is not null
                ? "Conta a pagar criada, liquidada na conta do extrato e item conciliado."
                : "Conta a receber criada, liquidada na conta do extrato e item conciliado.",
            itemId = resultado.ItemId,
            movimentacaoId = resultado.MovimentacaoId,
            contaPagarId = resultado.ContaPagarId,
            contaReceberId = resultado.ContaReceberId
        });
    }

    private async Task<string> IgnorarAsync(Guid conciliacaoId, Guid itemId, CancellationToken ct)
    {
        var ok = await conciliacao.IgnorarItemAsync(conciliacaoId, itemId, ct);

        if (!ok)
            return JsonSerializer.Serialize(new { erro = "Conciliação ou item não encontrado." });

        return JsonSerializer.Serialize(new
        {
            sucesso = true,
            mensagem = "Item ignorado na conciliação."
        });
    }
}

