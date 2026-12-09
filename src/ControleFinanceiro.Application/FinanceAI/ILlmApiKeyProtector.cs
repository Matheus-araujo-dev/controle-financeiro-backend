namespace ControleFinanceiro.Application.FinanceAI;

/// <summary>
/// Protege a chave do provedor de LLM em repouso (criptografia reversível).
/// Implementação em Infrastructure, com ASP.NET Data Protection.
/// </summary>
public interface ILlmApiKeyProtector
{
    string Protect(string chave);

    /// <summary>Descriptografa; retorna null quando o valor é nulo ou ilegível.</summary>
    string? Unprotect(string? valorProtegido);
}
