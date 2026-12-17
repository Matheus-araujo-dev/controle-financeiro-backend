using ControleFinanceiro.Application.FinanceAI.Agente.Referencias;
using ControleFinanceiro.Application.FinanceAI.Tools;

namespace ControleFinanceiro.Application.FinanceAI.Agente;

/// <summary>
/// Escolhe as ferramentas enviadas ao modelo em cada mensagem (SEG-08): as definições de ~65
/// ferramentas iam em todas as rodadas. Ferramentas de áreas específicas (fatura, conciliação,
/// investimentos, geração de arquivos...) só vão quando a mensagem fala do assunto, quando já
/// foram usadas nesta conversa ou quando há anexo. Toda ferramenta fora dos grupos abaixo
/// (lançamentos, buscas e listagens básicas, e qualquer ferramenta nova) vai sempre.
/// </summary>
public static class SelecaoFerramentas
{
    private sealed record Grupo(string[] Gatilhos, string[] Ferramentas, bool ComAnexo = false);

    private static readonly Grupo[] Grupos =
    [
        new(["fatura", "cartao", "cartoes", "credito", "parcelad"],
            ["buscar_faturas_cartao", "gerenciar_fatura", "gerenciar_cartao", "importar_fatura_cartao", "confirmar_importacao_fatura"],
            ComAnexo: true),
        new(["concilia", "extrato", "ofx", "conferir", "bater"],
            ["buscar_conciliacoes_bancarias", "criar_item_conciliacao", "gerenciar_item_conciliacao_bancaria", "listar_candidatos_conciliacao_bancaria", "ignorar_item_conciliacao",
             "listar_itens_pendentes_conciliacao", "vincular_item_conciliacao", "iniciar_conciliacao_bancaria", "iniciar_conciliacao_fatura",
             "processar_revisao_fatura", "previa_reembolso_item_fatura"],
            ComAnexo: true),
        new(["whatsapp", "zap", "importa"],
            ["buscar_importacoes_whatsapp", "gerenciar_importacao_whatsapp", "gerenciar_item_importacao_whatsapp",
             "importar_fatura_cartao", "confirmar_importacao_fatura"]),
        new(["grafico", "excel", "planilha", "pdf", "apresenta", "slide", "powerpoint", "relatorio", "export", "arquivo", "baixar"],
            ["gerar_apresentacao", "gerar_excel", "gerar_grafico", "gerar_pdf", "gerar_relatorio"]),
        new(["invest", "aplica", "rendiment", "cdb", "tesouro", "acoes", "fii", "poupanca", "carteira"],
            ["buscar_investimentos", "gerenciar_investimento"]),
        new(["plano", "planos", "meta", "orcamento", "objetivo", "limite", "economizar", "juntar"],
            ["buscar_planos", "gerenciar_plano", "buscar_metas_orcamento", "gerenciar_meta_orcamento"]),
        new(["boleto", "codigo de barras", "linha digitavel", "qr code", "qrcode", "pix copia", "copia e cola"],
            ["extrair_codigos_pagamento"], ComAnexo: true),
        new(["fechamento", "fechar", "fechad"],
            ["buscar_fechamentos_mensais", "gerenciar_fechamento"]),
        new(["compra planejada", "compras planejadas", "planejar", "quero comprar", "pretendo comprar", "lista de compra", "desejo"],
            ["gerenciar_compra_planejada"]),
        new(["recorren", "todo mes", "todos os meses", "mensalidade", "assinatura", "fixa", "fixo", "repetir"],
            ["listar_recorrencias", "gerenciar_recorrencia"]),
        new(["reembols", "ressarc", "devolv", "devoluc"],
            ["criar_reembolso", "criar_reembolso_conta_receber", "cancelar_reembolso", "gerenciar_reembolso_recorrente"]),
        new(["cadastr", "categoria", "pessoa", "fornecedor", "cliente", "conta bancaria", "contas bancarias", "forma de pagamento",
             "meio de pagamento", "banco", "renomear", "desativar", "excluir"],
            ["gerenciar_categoria", "gerenciar_pessoa", "gerenciar_conta_bancaria", "gerenciar_forma_pagamento", "gerenciar_cartao"]),
        new(["lixeira", "restaurar", "recuperar", "excluid", "apaguei", "desfazer", "desfaz", "excluir lancamento", "apagar"],
            ["listar_lixeira", "restaurar_da_lixeira", "desfazer_operacao", "excluir_lancamento"]),
        new(["transfer", "mover dinheiro", "passar dinheiro", "entre contas"],
            ["criar_transferencia", "editar_transferencia", "cancelar_transferencia", "buscar_transferencias"]),
        new(["anexo", "comprovante", "nota fiscal", "recibo", "documento"],
            ["buscar_anexos", "gerenciar_anexos"], ComAnexo: true),
        new(["membro", "quem gastou", "por pessoa", "cada um", "marido", "esposa", "filho", "filha"],
            ["buscar_gastos_por_membro"]),
        new(["fluxo", "projec", "proximos meses", "vai sobrar", "previs", "futuro"],
            ["projetar_fluxo_caixa"]),
        new(["compar", "versus", "mes passado", "mes anterior", "evolucao", "diferenca"],
            ["comparar_meses"]),
        new(["agenda", "pendencia", "vencimento", "vencendo", "alerta", "notifica"],
            ["buscar_agenda", "buscar_alertas"]),
        new(["alerta", "notifica", "aviso", "avisar", "lembrete", "lembrar", "push", "e-mail", "email"],
            ["buscar_alertas", "dispensar_alerta", "buscar_configuracao_alertas", "atualizar_configuracao_alertas"]),
        new(["simula", "vale a pena parcelar", "a vista ou parcelado"],
            ["simular_compra"]),
        new(["familia", "espaco", "membros", "quem participa"],
            ["buscar_familia"]),
        new(["historico", "auditoria", "quem alterou", "quem mudou", "quem criou", "quem excluiu", "quem apagou", "alteracoes"],
            ["buscar_historico", "buscar_auditoria"])
    ];

    private static readonly IReadOnlySet<string> Opcionais =
        Grupos.SelectMany(g => g.Ferramentas).ToHashSet(StringComparer.Ordinal);

    /// <summary>Ferramentas desta mensagem, na ordem original.</summary>
    public static List<IFinanceTool> Selecionar(
        IEnumerable<IFinanceTool> disponiveis,
        string? mensagem,
        IEnumerable<string> usadasNaConversa,
        bool comAnexo)
    {
        var texto = " " + CorrespondenciaTexto.Normalizar(mensagem) + " ";
        var incluidas = new HashSet<string>(usadasNaConversa, StringComparer.Ordinal);

        foreach (var grupo in Grupos)
        {
            if ((comAnexo && grupo.ComAnexo) || grupo.Gatilhos.Any(g => texto.Contains(g, StringComparison.Ordinal)))
                incluidas.UnionWith(grupo.Ferramentas);
        }

        return disponiveis.Where(t => !Opcionais.Contains(t.Name) || incluidas.Contains(t.Name)).ToList();
    }
}
