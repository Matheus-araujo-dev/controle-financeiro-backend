namespace ControleFinanceiro.Application.FinanceAI.Agente;

/// <summary>
/// Ferramentas que não criam, alteram nem excluem dados da família — as únicas
/// que um Visualizador pode executar. A lista é de permissão: ferramenta nova
/// que não entrar aqui é tratada como escrita (negada por padrão).
/// Gerar arquivo (PDF, planilha, gráfico) e montar a prévia de importação são
/// leituras: nada do cadastro ou dos lançamentos muda.
/// </summary>
public static class FerramentasSomenteLeitura
{
    public static IReadOnlySet<string> Nomes { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        "carregar_contexto",
        "descrever_operacoes",
        "consultar_manual",
        "buscar_agenda",
        "buscar_alertas",
        "buscar_configuracao_alertas",
        "buscar_anexos",
        "buscar_auditoria",
        "buscar_detalhe",
        "buscar_familia",
        "buscar_conciliacoes_bancarias",
        "buscar_contas_a_pagar",
        "buscar_contas_a_receber",
        "buscar_dashboard",
        "buscar_faturas_cartao",
        "buscar_fechamentos_mensais",
        "buscar_gastos_por_categoria",
        "buscar_gastos_por_membro",
        "buscar_historico",
        "buscar_importacoes_whatsapp",
        "buscar_investimentos",
        "buscar_metas_orcamento",
        "buscar_movimentacoes",
        "buscar_planos",
        "buscar_resumo_mensal",
        "buscar_saldo_atual",
        "buscar_transferencias",
        "comparar_meses",
        "extrair_codigos_pagamento",
        "gerar_apresentacao",
        "gerar_excel",
        "gerar_grafico",
        "gerar_pdf",
        "gerar_relatorio",
        "importar_fatura_cartao",
        "ler_documento_anexo",
        "listar_candidatos_conciliacao_bancaria",
        "listar_cartoes",
        "listar_categorias",
        "listar_contas_bancarias",
        "listar_itens_pendentes_conciliacao",
        "previa_reembolso_item_fatura",
        "listar_pessoas",
        "listar_lixeira",
        "listar_recorrencias",
        "projetar_fluxo_caixa",
        "simular_compra"
    };

    public static bool Contem(string nomeFerramenta) => Nomes.Contains(nomeFerramenta);
}
