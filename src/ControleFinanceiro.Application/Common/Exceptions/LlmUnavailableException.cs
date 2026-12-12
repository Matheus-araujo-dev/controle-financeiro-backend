namespace ControleFinanceiro.Application.Common.Exceptions;

/// <summary>
/// Falha ao chamar o provedor de LLM (ex.: saldo insuficiente — HTTP 402 —,
/// rate limit ou erro 5xx do provedor). Não é um erro da aplicação nem dos
/// dados do usuário: o provedor está indisponível e a operação pode ser
/// repetida depois que a causa (ex.: recarga de créditos do provedor) for resolvida.
/// A mensagem exposta ao cliente é genérica; o detalhe do provedor fica apenas
/// em <see cref="ProviderError"/>, para log.
/// </summary>
public sealed class LlmUnavailableException : Exception
{
    public LlmUnavailableException(int providerStatusCode, string? providerError = null)
        : base("O serviço de IA está indisponível no momento. Tente novamente mais tarde.")
    {
        ProviderStatusCode = providerStatusCode;
        ProviderError = Truncar(providerError);
    }

    /// <summary>
    /// Indisponibilidade sem chamada ao provedor (ex.: assistente desligado ou sem chave
    /// utilizável), com mensagem que diz ao usuário o que fazer.
    /// </summary>
    public LlmUnavailableException(string mensagem)
        : base(mensagem)
    {
        ProviderStatusCode = 0;
    }

    /// <summary>Status HTTP retornado pelo provedor de LLM.</summary>
    public int ProviderStatusCode { get; }

    /// <summary>Corpo do erro do provedor, truncado, apenas para log — nunca exposto ao cliente.</summary>
    public string? ProviderError { get; }

    private static string? Truncar(string? valor) =>
        valor is null ? null : valor.Length > 500 ? valor[..500] : valor;
}
