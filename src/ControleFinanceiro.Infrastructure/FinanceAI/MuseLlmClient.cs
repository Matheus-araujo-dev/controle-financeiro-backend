using System.Text.Json;
using System.Text.Json.Serialization;
using ControleFinanceiro.Application.Common.Exceptions;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.FinanceAI;
using ControleFinanceiro.Domain.FinanceAI;
using ControleFinanceiro.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace ControleFinanceiro.Infrastructure.FinanceAI;

/// <summary>
/// Adaptador do provedor "Muse": o Muse não expõe API pública para o backend
/// chamar, então a requisição é enfileirada na tabela muse_llm_solicitacoes
/// e a resposta é aguardada por polling no banco. O worker Muse (externo,
/// autenticado por X-Api-Key) busca as pendentes e responde pelos endpoints
/// de /api/v1/agente/muse.
/// </summary>
public sealed class MuseLlmClient(
    IServiceScopeFactory scopeFactory,
    IAppDbContext db,
    ICurrentUser currentUser,
    IClock clock,
    ILogger<MuseLlmClient> logger,
    TimeSpan? tempoMaximoEspera = null,
    TimeSpan? intervaloPolling = null,
    TimeSpan? tempoMaximoTotal = null) : ILlmClient
{
    public static readonly TimeSpan TempoMaximoEsperaPadrao = TimeSpan.FromSeconds(120);

    /// <summary>
    /// Teto da espera somada de todas as rodadas na mesma requisição (o cliente é Scoped). Sem ele, 15 rodadas
    /// de até 120 s seguravam a requisição do usuário além de qualquer timeout de proxy (PERF-09).
    /// </summary>
    public static readonly TimeSpan TempoMaximoTotalPadrao = TimeSpan.FromSeconds(180);

    public static readonly TimeSpan IntervaloPollingPadrao = TimeSpan.FromSeconds(2);

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly TimeSpan _tempoMaximoEspera = tempoMaximoEspera ?? TempoMaximoEsperaPadrao;
    private readonly TimeSpan _intervaloPolling = intervaloPolling ?? IntervaloPollingPadrao;
    private readonly TimeSpan _tempoMaximoTotal = tempoMaximoTotal ?? TempoMaximoTotalPadrao;
    private DateTime? _inicioPrimeiraRodada;

    public async Task<LlmCompletion> CompleteAsync(LlmRequest request, CancellationToken cancellationToken)
    {
        var familiaId = db.WorkspaceCorrente ?? currentUser.FamiliaId
            ?? throw new InvalidOperationException("Família não identificada.");

        var criadaEm = clock.UtcNow;
        _inicioPrimeiraRodada ??= criadaEm;
        var limiteTotal = _inicioPrimeiraRodada.Value + _tempoMaximoTotal;
        if (criadaEm >= limiteTotal)
            throw new LlmUnavailableException(503, "tempo total de espera pelo worker Muse esgotado nesta requisição");

        var expiraEm = criadaEm + _tempoMaximoEspera;
        if (expiraEm > limiteTotal)
            expiraEm = limiteTotal;
        var requestJson = JsonSerializer.Serialize(request, JsonOpts);

        Guid solicitacaoId;
        await using (var scope = scopeFactory.CreateAsyncScope())
        {
            var scopedDb = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
            var solicitacao = MuseLlmSolicitacao.Criar(familiaId, requestJson, criadaEm, expiraEm);
            scopedDb.MuseLlmSolicitacoes.Add(solicitacao);
            await scopedDb.SaveChangesAsync(cancellationToken);
            solicitacaoId = solicitacao.Id;
        }

        logger.LogInformation(
            "Solicitação Muse {SolicitacaoId} enfileirada para a família {FamiliaId}; aguardando resposta até {ExpiraEm}.",
            solicitacaoId, familiaId, expiraEm);

        // Polling em escopos próprios: o DbContext da requisição não é usado
        // aqui (o agente o utiliza para a conversa) e o filtro de tenant não
        // pode vazar solicitações de outra família — o filtro é por Id.
        while (clock.UtcNow < expiraEm)
        {
            var atual = await BuscarAsync(solicitacaoId, cancellationToken);

            if (atual?.Status == StatusMuseSolicitacao.Respondida && atual.ResponseJson is not null)
            {
                LlmCompletion? completion;
                try
                {
                    completion = JsonSerializer.Deserialize<LlmCompletion>(atual.ResponseJson, JsonOpts);
                }
                catch (JsonException)
                {
                    // Resposta malformada do worker: mesma falha acionável (503) de
                    // uma resposta inválida, sem vazar o conteúdo ao cliente.
                    throw new LlmUnavailableException(503, "resposta do worker Muse inválida");
                }

                if (completion is not null)
                    return completion;

                throw new LlmUnavailableException(503, "resposta do worker Muse inválida");
            }

            if (atual?.Status == StatusMuseSolicitacao.Expirada)
                break;

            var restante = expiraEm - clock.UtcNow;
            var espera = restante < _intervaloPolling ? restante : _intervaloPolling;
            if (espera <= TimeSpan.Zero)
                break;

            await Task.Delay(espera, cancellationToken);
        }

        await MarcarExpiradaAsync(solicitacaoId, cancellationToken);
        logger.LogWarning("Solicitação Muse {SolicitacaoId} expirou sem resposta do worker.", solicitacaoId);
        throw new LlmUnavailableException(503, "tempo esgotado aguardando resposta do worker Muse");
    }

    private async Task<MuseLlmSolicitacao?> BuscarAsync(Guid solicitacaoId, CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var scopedDb = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
        return await scopedDb.MuseLlmSolicitacoes
            .IgnoreQueryFilters()
            .AsNoTracking()
            .FirstOrDefaultAsync(s => s.Id == solicitacaoId, cancellationToken);
    }

    private async Task MarcarExpiradaAsync(Guid solicitacaoId, CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var scopedDb = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
            var solicitacao = await scopedDb.MuseLlmSolicitacoes
                .IgnoreQueryFilters()
                .FirstOrDefaultAsync(s => s.Id == solicitacaoId, cancellationToken);

            if (solicitacao is null)
                return;

            solicitacao.MarcarExpirada();
            await scopedDb.SaveChangesAsync(cancellationToken);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Falha ao marcar solicitação Muse {SolicitacaoId} como expirada.", solicitacaoId);
        }
    }
}
