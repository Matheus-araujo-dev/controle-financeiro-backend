using ControleFinanceiro.SharedKernel.Common;

namespace ControleFinanceiro.Domain.FinanceAI;

/// <summary>Provedores de LLM suportados pela configuração por família.</summary>
public static class LlmProviders
{
    public const string Anthropic = "Anthropic";
    public const string OpenAiCompatible = "OpenAiCompatible";
    public const string Muse = "Muse";

    public static readonly IReadOnlyList<string> Todos = [Anthropic, OpenAiCompatible, Muse];

    public static bool EhValido(string? provider) =>
        provider is not null && Todos.Contains(provider, StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// Configuração da LLM por família (workspace), editável na UI em /seguranca/llm.
/// Quando existe, prevalece sobre a seção FinanceAI do appsettings; sem ela,
/// vale o appsettings. A chave do provedor é guardada apenas criptografada
/// (<see cref="ChaveProtegida"/>) e nunca é devolvida pela API.
/// AtualizadoEm/AtualizadoPor são os campos de auditoria herdados
/// (<see cref="AuditableEntity.UpdatedAtUtc"/> / <see cref="AuditableEntity.UpdatedBy"/>).
/// </summary>
public sealed class ConfiguracaoLlm : TenantEntity
{
    private ConfiguracaoLlm() { }

    public string Provider { get; private set; } = LlmProviders.Anthropic;

    public string? BaseUrl { get; private set; }

    public string FastModel { get; private set; } = string.Empty;

    public string ReasoningModel { get; private set; } = string.Empty;

    public int MaxTokens { get; private set; }

    public bool Enabled { get; private set; }

    /// <summary>Chave do provedor criptografada com ASP.NET Data Protection. Nunca logar nem expor.</summary>
    public string? ChaveProtegida { get; private set; }

    /// <summary>Últimos 4 caracteres da chave, apenas para exibição ("••••1234").</summary>
    public string? ChaveUltimos4 { get; private set; }

    public static ConfiguracaoLlm Criar(
        Guid familiaId,
        string provider,
        string? baseUrl,
        string fastModel,
        string reasoningModel,
        int maxTokens,
        bool enabled,
        string? chaveProtegida,
        string? chaveUltimos4)
    {
        var config = new ConfiguracaoLlm();
        config.AtribuirFamilia(familiaId);
        config.Aplicar(provider, baseUrl, fastModel, reasoningModel, maxTokens, enabled);
        config.ChaveProtegida = chaveProtegida;
        config.ChaveUltimos4 = chaveUltimos4;
        return config;
    }

    /// <param name="manterChave">true para manter a chave criptografada atual (PUT sem chave nova).</param>
    public void Atualizar(
        string provider,
        string? baseUrl,
        string fastModel,
        string reasoningModel,
        int maxTokens,
        bool enabled,
        string? chaveProtegida,
        string? chaveUltimos4,
        bool manterChave)
    {
        Aplicar(provider, baseUrl, fastModel, reasoningModel, maxTokens, enabled);

        if (!manterChave)
        {
            ChaveProtegida = chaveProtegida;
            ChaveUltimos4 = chaveUltimos4;
        }
    }

    private void Aplicar(
        string provider,
        string? baseUrl,
        string fastModel,
        string reasoningModel,
        int maxTokens,
        bool enabled)
    {
        Provider = provider.Trim();
        BaseUrl = string.IsNullOrWhiteSpace(baseUrl) ? null : baseUrl.Trim();
        FastModel = fastModel.Trim();
        ReasoningModel = reasoningModel.Trim();
        MaxTokens = Math.Clamp(maxTokens, 1, 8192);
        Enabled = enabled;
    }
}
