using ControleFinanceiro.Application.FinanceAI;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Logging;

namespace ControleFinanceiro.Infrastructure.FinanceAI;

/// <summary>
/// Criptografia reversível da chave do provedor com ASP.NET Data Protection.
/// Propósito dedicado e versionado: girar o propósito invalida chaves antigas
/// de propósito (o usuário recadastra a chave na UI).
/// Limitação conhecida: as chaves do Data Protection usam o armazenamento
/// padrão do host. Se o host for recriado sem persistir
/// ~/.aspnet/DataProtection-Keys, as chaves guardadas deixam de ser legíveis
/// (o serviço trata como ausente e loga um aviso) e precisam ser recadastradas.
/// Em produção, persistir as chaves do Data Protection (volume, Key Vault ou
/// similar) é o próximo passo de endurecimento.
/// </summary>
public sealed class LlmApiKeyProtector(
    IDataProtectionProvider protectionProvider,
    ILogger<LlmApiKeyProtector> logger) : ILlmApiKeyProtector
{
    private const string Proposito = "ControleFinanceiro.FinanceAI.ConfiguracaoLlm.v1";

    private readonly IDataProtector _protector = protectionProvider.CreateProtector(Proposito);

    public string Protect(string chave) => _protector.Protect(chave);

    public string? Unprotect(string? valorProtegido)
    {
        if (string.IsNullOrWhiteSpace(valorProtegido))
            return null;

        try
        {
            return _protector.Unprotect(valorProtegido);
        }
        catch (Exception ex)
        {
            // Valor ilegível (ex.: chaves do Data Protection perdidas após
            // recriação do host): trata como ausente, sem expor nada.
            logger.LogWarning(ex, "Não foi possível descriptografar a chave da LLM armazenada.");
            return null;
        }
    }
}
