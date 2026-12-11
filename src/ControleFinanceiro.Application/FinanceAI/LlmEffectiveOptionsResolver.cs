using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ControleFinanceiro.Application.FinanceAI;

/// <summary>Configuração da LLM vigente para a requisição corrente.</summary>
public interface ILlmEffectiveOptionsResolver
{
    /// <summary>
    /// Configuração do banco (por família) prevalece sobre o appsettings;
    /// sem linha no banco, devolve o appsettings como está.
    /// </summary>
    Task<LlmOptions> ResolverAsync(CancellationToken cancellationToken);
}

public sealed class LlmEffectiveOptionsResolver(
    IAppDbContext db,
    ICurrentUser currentUser,
    IOptions<LlmOptions> appsettings,
    ILlmApiKeyProtector protector,
    ILogger<LlmEffectiveOptionsResolver> logger) : ILlmEffectiveOptionsResolver
{
    public async Task<LlmOptions> ResolverAsync(CancellationToken cancellationToken)
    {
        var baseOptions = appsettings.Value;

        // A família corrente do DbContext prevalece sobre o usuário corrente:
        // no fluxo WhatsApp ela é a família do remetente, definida por
        // WhatsappMensagemService antes de chamar o agente.
        var familiaId = db.WorkspaceCorrente ?? currentUser.FamiliaId;
        if (familiaId is null)
            return baseOptions;

        var cfg = await db.ConfiguracoesLlm.AsNoTracking()
            .FirstOrDefaultAsync(c => c.FamiliaId == familiaId.Value, cancellationToken);

        if (cfg is null)
            return baseOptions;

        var apiKey = string.Empty;
        if (!string.IsNullOrWhiteSpace(cfg.ChaveProtegida))
        {
            apiKey = protector.Unprotect(cfg.ChaveProtegida) ?? string.Empty;
            if (string.IsNullOrEmpty(apiKey))
            {
                logger.LogWarning(
                    "Não foi possível descriptografar a chave da LLM da família {FamiliaId}; tratando como ausente.",
                    familiaId);
            }
        }

        return new LlmOptions
        {
            Provider = cfg.Provider,
            BaseUrl = cfg.BaseUrl ?? string.Empty,
            FastModel = cfg.FastModel,
            ReasoningModel = cfg.ReasoningModel,
            MaxTokens = cfg.MaxTokens,
            Enabled = cfg.Enabled,
            ApiKey = apiKey,
            DefinidaPelaFamilia = true
        };
    }
}
