using System.Text.Json;
using System.Text.Json.Nodes;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.Conciliacao;
using ControleFinanceiro.Application.FinanceAI.Agente.Referencias;
using ControleFinanceiro.Contracts.Conciliacao;
using Microsoft.EntityFrameworkCore;

using ControleFinanceiro.Application.FinanceAI.Agente;

namespace ControleFinanceiro.Application.FinanceAI.Tools;

public sealed class VincularItemConciliacaoTool(
    ConciliacaoFaturaAppService conciliacao, IAppDbContext db, IReferenciaResolver referencias, ControleFinanceiro.SharedKernel.Abstractions.IClock clock)
    : IFinanceTool, IFerramentaComSimulacaoPrevia
{
    public string Name => "vincular_item_conciliacao";
    public string Description => "Vincula um item da fatura a um lançamento já existente no sistema (conciliação), como na tela de revisão. Ajusta valor se necessário, pode gerar reembolso do item e aprende as preferências do estabelecimento (aprender/camposParaAprender) para futuras importações. Se a parcela do lançamento diverge da do item (ex.: lançado 1/1 e parcelado pelo banco, candidato 'a conferir'), o vínculo exige aceitarParcelaDivergente=true, igual à tela; a parcela registrada não é alterada.";
    public string InputSchema => """
        {
          "type": "object",
          "properties": {
            "faturaId": { "type": "string", "description": "ID da fatura (GUID)" },
            "conciliacaoId": { "type": "string", "description": "ID da sessão de conciliação (GUID)" },
            "itemId": { "type": "string", "description": "ID do item pendente (GUID)" },
            "contaPagarId": { "type": "string", "description": "ID do lançamento existente para vincular (GUID)" },
            "valorEsperadoSistema": { "type": "number", "description": "Valor atual do lançamento no sistema (para validação de concorrência)" },
            "usarValorFatura": { "type": "boolean", "description": "Se true, ajusta o valor do lançamento para o valor da fatura quando há diferença. Padrão: true." },
            "aceitarLeituraParcial": { "type": "boolean", "description": "Aceite explícito da leitura parcial da fatura (soma dos itens diferente do total do documento), só depois de o usuário concordar — o mesmo botão \"Aceitar leitura parcial\" da tela. Sem ele, revisão com leitura parcial recusa o item. Padrão: false." },
            "aceitarParcelaDivergente": { "type": "boolean", "description": "Confirmação explícita para vincular quando a parcela do lançamento diverge da parcela do item (candidato a conferir). Sem ela, o vínculo divergente é recusado. Padrão: false." },
            "aprender": { "type": "boolean", "description": "Lembrar as preferências deste estabelecimento. Padrão: true, como na tela." },
            "camposParaAprender": { "type": "array", "items": { "type": "string", "enum": ["descricao", "pagadorId", "recebedorId", "rateios", "ehRecorrente", "gerarReembolso", "reembolsoPagadoresIds", "pagadoresAdicionaisIds"] }, "description": "Quais campos lembrar; omitido = todos." },
            "reembolso": { "type": "object", "description": "Gera reembolso deste item, como na tela (só se o lançamento ainda não tiver reembolso).", "properties": { "pagadoresNomes": { "type": "array", "items": { "type": "string" } }, "formaPagamentoNome": { "type": "string" }, "contaGerencialNome": { "type": "string", "description": "Categoria de receita do reembolso" }, "valorTotal": { "type": "number" }, "parcelarIgual": { "type": "boolean" }, "dataVencimento": { "type": "string", "description": "DD/MM/YYYY; padrão: vencimento da fatura" }, "descricao": { "type": "string" }, "observacao": { "type": "string" } }, "required": ["pagadoresNomes", "formaPagamentoNome"] }
          },
          "required": ["faturaId", "conciliacaoId", "itemId", "contaPagarId", "valorEsperadoSistema"]
        }
        """;

    public async Task<string> ExecuteAsync(string inputJson, ToolContext context, CancellationToken cancellationToken)
    {
        var input = JsonNode.Parse(inputJson);

        if (!Guid.TryParse(input?["faturaId"]?.GetValue<string>(), out var faturaId))
            return JsonSerializer.Serialize(new { erro = "faturaId inválido." });
        if (!Guid.TryParse(input?["conciliacaoId"]?.GetValue<string>(), out var conciliacaoId))
            return JsonSerializer.Serialize(new { erro = "conciliacaoId inválido." });
        if (!Guid.TryParse(input?["itemId"]?.GetValue<string>(), out var itemId))
            return JsonSerializer.Serialize(new { erro = "itemId inválido." });
        if (!Guid.TryParse(input?["contaPagarId"]?.GetValue<string>(), out var contaPagarId))
            return JsonSerializer.Serialize(new { erro = "contaPagarId inválido." });

        var valorEsperado = input?["valorEsperadoSistema"]?.GetValue<decimal>() ?? 0;
        var usarValorFatura = input?["usarValorFatura"]?.GetValue<bool>() ?? true;
        var aceitarParcelaDivergente = input?["aceitarParcelaDivergente"]?.GetValue<bool>() ?? false;

        // Padrões do reembolso (valor/vencimento) vêm do item e da fatura, como na tela.
        var item = await db.ItensConciliacao.AsNoTracking()
            .Where(i => i.Id == itemId && i.ConciliacaoId == conciliacaoId)
            .Select(i => new { i.Valor, i.Descricao })
            .FirstOrDefaultAsync(cancellationToken);
        var vencimento = await db.FaturasCartao.AsNoTracking()
            .Where(f => f.Id == faturaId)
            .Select(f => (DateOnly?)f.DataVencimento)
            .FirstOrDefaultAsync(cancellationToken);
        var (lidas, erroOpcoes) = await new LeitorOpcoesItemFatura(referencias).LerAsync(
            input, item?.Valor ?? valorEsperado, vencimento ?? DateOnly.FromDateTime(DateTime.UtcNow),
            vencimento?.Day ?? 1, vencimento ?? DateOnly.FromDateTime(DateTime.UtcNow),
            item?.Descricao ?? "item da fatura", permitirRecebedorNovo: false, cancellationToken);
        if (erroOpcoes is not null)
            return JsonSerializer.Serialize(new { erro = erroOpcoes });
        var opcoes = lidas!.Opcoes;

        var request = new VincularItemFaturaRequest(contaPagarId, valorEsperado, usarValorFatura,
            Aprender: opcoes.Aprender ?? true,
            CamposParaAprender: opcoes.CamposParaAprender,
            Reembolso: opcoes.Reembolso,
            AceitarParcelaDivergente: aceitarParcelaDivergente);

        try
        {
            if (input?["aceitarLeituraParcial"]?.GetValue<bool>() == true)
                await conciliacao.AceitarLeituraParcialAsync(faturaId, conciliacaoId, clock.UtcNow, cancellationToken);
            var ok = await conciliacao.VincularAsync(faturaId, conciliacaoId, itemId, request, cancellationToken);
            if (!ok)
                return JsonSerializer.Serialize(new { erro = "Item ou sessão de conciliação não encontrados." });

            return JsonSerializer.Serialize(new
            {
                sucesso = true,
                mensagem = "Item vinculado com sucesso ao lançamento existente."
                    + (opcoes.Reembolso is not null ? " Reembolso gerado." : "")
                    + ((opcoes.Aprender ?? true) ? " Preferências do estabelecimento foram salvas." : ""),
                itemId,
                contaPagarId
            });
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or FormatException or InvalidDataException)
        {
            // CC-03: classifica pelo tipo da exceção, não pelo texto da mensagem.
            return ErroFerramenta.Criar(CodigoErroFerramenta.RegraNegocio, ex.Message,
                proximoPasso: "Explique o problema ao usuário e ajuste os dados com ele antes de tentar de novo. " +
                    "Se for parcelamento divergente e o usuário confirmar o vínculo mesmo assim, repita com aceitarParcelaDivergente=true.");
        }
    }
}
