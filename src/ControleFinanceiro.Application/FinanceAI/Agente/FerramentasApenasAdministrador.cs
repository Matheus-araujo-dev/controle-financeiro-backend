using System.Text.Json.Nodes;
using ControleFinanceiro.Application.FinanceAI.Agente.Operacoes;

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
        "confirmar_importacao_fatura",
        "gerenciar_categoria",
        "gerenciar_fatura",
        "gerenciar_fechamento",
        "gerenciar_forma_pagamento",
        "gerenciar_meta_orcamento"
    };

    public static bool Contem(string nomeFerramenta) => Nomes.Contains(nomeFerramenta);

    /// <summary>
    /// Ações de uma ferramenta [admin] que o Membro também executa, espelhando a API REST
    /// (endpoint sem <c>[ApenasAdministrador]</c>). Decisão do dono: o código de pagamento da
    /// fatura (<c>PUT /faturas/{id}/codigo-pagamento</c>) é de admin e de membro; pagar, fechar,
    /// estornar e reabrir continuam só de administrador. O Visualizador segue barrado antes.
    /// </summary>
    public static IReadOnlyDictionary<string, IReadOnlySet<string>> AcoesLiberadasAoMembro { get; } =
        new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal)
        {
            ["gerenciar_fatura"] = new HashSet<string>(StringComparer.Ordinal) { GerenciarFaturaOperacao.AcaoCodigo }
        };

    /// <summary>
    /// A chamada exige administrador? Ferramenta fora da lista: não. Na lista: sim, exceto quando
    /// a ação (ou a de todos os itens de um lote) está em <see cref="AcoesLiberadasAoMembro"/>.
    /// Ação ausente ou não reconhecida exige administrador (nada é liberado por omissão).
    /// </summary>
    public static bool ExigeAdministrador(string nomeFerramenta, JsonObject? entrada)
    {
        if (!Contem(nomeFerramenta))
            return false;
        if (entrada is null || !AcoesLiberadasAoMembro.TryGetValue(nomeFerramenta, out var liberadas))
            return true;

        IEnumerable<JsonNode?> chamadas = entrada[FerramentasComLote.CampoItens] is JsonArray itens ? itens : [entrada];
        var lista = chamadas.ToList();
        return lista.Count == 0 || !lista.All(c => AcaoDe(nomeFerramenta, c) is { } acao && liberadas.Contains(acao));
    }

    private static string? AcaoDe(string nomeFerramenta, JsonNode? chamada)
    {
        if (chamada is not JsonObject obj || obj["acao"] is not JsonValue valor || !valor.TryGetValue<string>(out var acao))
            return null;
        return nomeFerramenta == "gerenciar_fatura" ? GerenciarFaturaOperacao.NormalizarAcao(acao) : acao;
    }
}
