namespace ControleFinanceiro.Application.FinanceAI.Agente;

/// <summary>
/// Ferramentas que só o Administrador da família executa. A regra é aplicada
/// uma vez, no despacho (chat, WhatsApp e MCP), e não depende de cada
/// ferramenta lembrar de conferir o papel.
/// <para>
/// <c>gerenciar_fechamento</c> espelha o <c>[ApenasAdministrador]</c> de fechar
/// e reabrir competência na API REST. As demais já eram restritas a
/// administradores dentro de cada ferramenta; a lista mantém essa regra em um
/// lugar só.
/// </para>
/// </summary>
public static class FerramentasApenasAdministrador
{
    public static IReadOnlySet<string> Nomes { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        "cancelar_lancamento",
        "cancelar_reembolso",
        "confirmar_importacao_fatura",
        "criar_reembolso",
        "criar_reembolso_conta_receber",
        "gerenciar_categoria",
        "gerenciar_fatura",
        "gerenciar_fechamento",
        "gerenciar_forma_pagamento",
        "gerenciar_meta_orcamento",
        "gerenciar_recorrencia",
        "gerenciar_reembolso_recorrente"
    };

    public static bool Contem(string nomeFerramenta) => Nomes.Contains(nomeFerramenta);
}
