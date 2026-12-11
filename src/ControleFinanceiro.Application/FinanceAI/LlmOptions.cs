namespace ControleFinanceiro.Application.FinanceAI;

public sealed class LlmOptions
{
    public const string SectionName = "FinanceAI";

    public string ApiKey { get; set; } = string.Empty;

    /// <summary>
    /// Provider da LLM: "Anthropic", "OpenAiCompatible" (OpenAI, Groq, etc.) ou "Muse".
    /// "Muse" usa a fila de solicitações (MuseLlmSolicitacao) respondida pelo
    /// worker Muse, sem chamar API de provedor.
    /// </summary>
    public string Provider { get; set; } = "Anthropic";

    /// <summary>
    /// Base URL da API. Usado apenas quando Provider = OpenAiCompatible.
    /// Exemplos: https://api.openai.com/v1
    /// </summary>
    public string BaseUrl { get; set; } = string.Empty;

    public string FastModel { get; set; } = "claude-haiku-4-5-20251001";
    public string ReasoningModel { get; set; } = "claude-sonnet-4-6";
    public int MaxTokens { get; set; } = 1024;
    public bool Enabled { get; set; } = false;

    /// <summary>
    /// true quando a configuração veio do banco (definida pelo administrador da
    /// família) e não do appsettings: a BaseUrl é dado de usuário e só pode
    /// apontar para destino público.
    /// </summary>
    public bool DefinidaPelaFamilia { get; set; }

    public bool IsOpenAiCompatible =>
        string.Equals(Provider, "OpenAiCompatible", StringComparison.OrdinalIgnoreCase);

    public bool IsMuse =>
        string.Equals(Provider, "Muse", StringComparison.OrdinalIgnoreCase);
}
