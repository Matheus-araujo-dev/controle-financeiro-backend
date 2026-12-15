namespace ControleFinanceiro.SharedKernel.Common;

/// <summary>
/// Canal por onde a alteração auditada entrou: a tela do app, o MCP, o assistente do chat, uma
/// integração por API key, uma importação (fatura ou WhatsApp), a recorrência automática ou um
/// job do sistema. Gravado em <c>audit_trail_entries.origem</c>; linhas antigas ficam nulas.
/// </summary>
public static class OrigemAuditoria
{
    public const string Tela = "Tela";
    public const string Mcp = "Mcp";
    public const string Assistente = "Assistente";
    public const string Integracao = "Integracao";
    public const string ImportacaoFatura = "ImportacaoFatura";
    public const string ImportacaoWhatsapp = "ImportacaoWhatsapp";
    public const string Recorrencia = "Recorrencia";
    public const string Sistema = "Sistema";

    public const int TamanhoMaximo = 40;

    public static IReadOnlyDictionary<string, string> Rotulos { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        [Tela] = "Tela",
        [Mcp] = "MCP",
        [Assistente] = "Assistente",
        [Integracao] = "Integração (API key)",
        [ImportacaoFatura] = "Importação de fatura",
        [ImportacaoWhatsapp] = "Importação do WhatsApp",
        [Recorrencia] = "Recorrência automática",
        [Sistema] = "Sistema"
    };

    public static bool EhValida(string? origem) => origem is not null && Rotulos.ContainsKey(origem);

    public static string Rotulo(string? origem) =>
        origem is not null && Rotulos.TryGetValue(origem, out var rotulo) ? rotulo : "Não registrada";

    /// <summary>
    /// Canal de uma requisição HTTP pelo caminho: MCP, assistente, importações; fora delas, API key é
    /// integração e login de pessoa é a tela. Nulo quando não há requisição (job em segundo plano).
    /// </summary>
    public static string? DaRequisicao(string? caminho, bool autenticado, bool porApiKey)
    {
        if (caminho is null)
        {
            return null;
        }

        static bool Comeca(string caminho, string prefixo) =>
            caminho.StartsWith(prefixo, StringComparison.OrdinalIgnoreCase);

        if (Comeca(caminho, "/api/v1/mcp")) return Mcp;
        if (Comeca(caminho, "/api/v1/agente/whatsapp") || Comeca(caminho, "/api/v1/importacoes-whatsapp")) return ImportacaoWhatsapp;
        if (Comeca(caminho, "/api/v1/agente")) return Assistente;
        if (Comeca(caminho, "/api/v1/faturas/importacoes")) return ImportacaoFatura;
        if (porApiKey) return Integracao;
        return autenticado ? Tela : Sistema;
    }
}
