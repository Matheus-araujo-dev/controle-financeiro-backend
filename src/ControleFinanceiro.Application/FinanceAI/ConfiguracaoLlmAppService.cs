using ControleFinanceiro.Application.Common.Exceptions;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.Common.Validation;
using ControleFinanceiro.Contracts.FinanceAI;
using ControleFinanceiro.Domain.FinanceAI;
using ControleFinanceiro.Domain.Identidade;
using ControleFinanceiro.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace ControleFinanceiro.Application.FinanceAI;

public sealed class ConfiguracaoLlmAppService(
    IAppDbContext db,
    ICurrentUser currentUser,
    IClock clock,
    ILlmApiKeyProtector protector,
    IOptions<LlmOptions> appsettings)
{
    /// <summary>
    /// Configuração vigente. Sem linha no banco, devolve o appsettings (origem
    /// "appsettings"); com linha, devolve o banco (origem "banco") — sem a chave.
    /// </summary>
    public async Task<ConfiguracaoLlmResponse> ObterAsync(CancellationToken ct)
    {
        var familiaId = ExigirFamiliaAdministrada();

        var cfg = await db.ConfiguracoesLlm.AsNoTracking()
            .FirstOrDefaultAsync(c => c.FamiliaId == familiaId, ct);
        var pendentes = await ContarPendentesAsync(familiaId, ct);

        if (cfg is null)
        {
            var padrao = appsettings.Value;
            return new ConfiguracaoLlmResponse(
                padrao.Provider,
                string.IsNullOrWhiteSpace(padrao.BaseUrl) ? null : padrao.BaseUrl,
                padrao.FastModel,
                padrao.ReasoningModel,
                padrao.MaxTokens,
                padrao.Enabled,
                !string.IsNullOrWhiteSpace(padrao.ApiKey),
                null,
                "appsettings",
                pendentes,
                null,
                null);
        }

        return Projetar(cfg, pendentes);
    }

    /// <summary>
    /// Cria ou atualiza a configuração da família. PUT com <c>Chave</c> vazia
    /// mantém a chave anterior; <c>LimparChave</c> a remove.
    /// </summary>
    public async Task<ConfiguracaoLlmResponse> SalvarAsync(SalvarConfiguracaoLlmRequest request, CancellationToken ct)
    {
        var familiaId = ExigirFamiliaAdministrada();
        Validar(request);

        var cfg = await db.ConfiguracoesLlm
            .FirstOrDefaultAsync(c => c.FamiliaId == familiaId, ct);

        string? chaveProtegida = null;
        string? ultimos4 = null;
        var manterChave = false;

        if (request.LimparChave)
        {
            // chaveProtegida/ultimos4 ficam nulos: a chave é removida.
        }
        else if (!string.IsNullOrWhiteSpace(request.Chave))
        {
            var chaveLimpa = request.Chave.Trim();
            chaveProtegida = protector.Protect(chaveLimpa);
            ultimos4 = chaveLimpa.Length <= 4 ? chaveLimpa : chaveLimpa[^4..];
        }
        else
        {
            manterChave = true;
        }

        if (cfg is null)
        {
            cfg = ConfiguracaoLlm.Criar(
                familiaId,
                request.Provider,
                request.BaseUrl,
                request.FastModel,
                request.ReasoningModel,
                request.MaxTokens,
                request.Enabled,
                chaveProtegida,
                ultimos4);
            db.ConfiguracoesLlm.Add(cfg);
        }
        else
        {
            cfg.Atualizar(
                request.Provider,
                request.BaseUrl,
                request.FastModel,
                request.ReasoningModel,
                request.MaxTokens,
                request.Enabled,
                chaveProtegida,
                ultimos4,
                manterChave);
        }

        await db.SaveChangesAsync(ct);
        return Projetar(cfg, await ContarPendentesAsync(familiaId, ct));
    }

    /// <summary>
    /// Remove a configuração do banco: a família volta a usar o appsettings.
    /// </summary>
    public async Task<bool> RemoverAsync(CancellationToken ct)
    {
        var familiaId = ExigirFamiliaAdministrada();

        var cfg = await db.ConfiguracoesLlm
            .FirstOrDefaultAsync(c => c.FamiliaId == familiaId, ct);

        if (cfg is null)
            return false;

        db.ConfiguracoesLlm.Remove(cfg);
        await db.SaveChangesAsync(ct);
        return true;
    }

    private async Task<int> ContarPendentesAsync(Guid familiaId, CancellationToken ct) =>
        await db.MuseLlmSolicitacoes.AsNoTracking()
            .CountAsync(
                s => s.FamiliaId == familiaId
                    && s.Status == StatusMuseSolicitacao.Pendente
                    && s.ExpiraEm > clock.UtcNow,
                ct);

    private static ConfiguracaoLlmResponse Projetar(ConfiguracaoLlm cfg, int pendentes) =>
        new(
            cfg.Provider,
            cfg.BaseUrl,
            cfg.FastModel,
            cfg.ReasoningModel,
            cfg.MaxTokens,
            cfg.Enabled,
            !string.IsNullOrWhiteSpace(cfg.ChaveProtegida),
            cfg.ChaveUltimos4,
            "banco",
            pendentes,
            cfg.UpdatedAtUtc,
            cfg.UpdatedBy);

    private static void Validar(SalvarConfiguracaoLlmRequest request)
    {
        var erros = new Dictionary<string, string[]>();

        if (!LlmProviders.EhValido(request.Provider))
            erros["provider"] = ["Provedor inválido. Use Anthropic, OpenAiCompatible ou Muse."];
        if (string.IsNullOrWhiteSpace(request.FastModel))
            erros["fastModel"] = ["Modelo rápido é obrigatório."];
        if (string.IsNullOrWhiteSpace(request.ReasoningModel))
            erros["reasoningModel"] = ["Modelo de raciocínio é obrigatório."];
        if (request.MaxTokens < 1 || request.MaxTokens > 8192)
            erros["maxTokens"] = ["MaxTokens deve estar entre 1 e 8192."];
        if (string.Equals(request.Provider, LlmProviders.OpenAiCompatible, StringComparison.OrdinalIgnoreCase)
            && string.IsNullOrWhiteSpace(request.BaseUrl))
            erros["baseUrl"] = ["BaseUrl é obrigatória para o provedor OpenAI-compatível."];
        if (!string.IsNullOrWhiteSpace(request.BaseUrl)
            && !Uri.TryCreate(request.BaseUrl.Trim(), UriKind.Absolute, out _))
            erros["baseUrl"] = ["BaseUrl deve ser uma URL absoluta válida."];
        else if (!string.IsNullOrWhiteSpace(request.BaseUrl) && !DestinoExternoSeguro.UrlPermitida(request.BaseUrl))
            erros["baseUrl"] = ["BaseUrl deve usar https e apontar para um endereço público (sem IP interno, localhost ou credenciais na URL)."];

        if (erros.Count > 0)
            throw new ApplicationValidationException("Configuração da LLM inválida.", erros);
    }

    /// <summary>
    /// Mesmo critério usado por ApiKeyAppService: gerenciar a configuração da
    /// LLM é uma ação de administrador do workspace.
    /// </summary>
    private Guid ExigirFamiliaAdministrada()
    {
        var familiaId = currentUser.FamiliaId
            ?? throw new AuthenticationFailedException("Usuário sem família associada.");

        if (!string.Equals(currentUser.Papel, PapelFamilia.Administrador.ToString(), StringComparison.OrdinalIgnoreCase))
        {
            throw new ApplicationValidationException(
                "Apenas administradores do workspace podem executar esta acao.",
                new Dictionary<string, string[]> { ["papel"] = ["Permissão insuficiente."] });
        }

        return familiaId;
    }
}
