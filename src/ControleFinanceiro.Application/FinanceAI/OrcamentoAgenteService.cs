using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Domain.FinanceAI;
using ControleFinanceiro.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ControleFinanceiro.Application.FinanceAI;

/// <summary>Limites de custo do agente (seção <c>FinanceAI:Orcamento</c>).</summary>
public sealed class OrcamentoAgenteOptions
{
    public const string SectionName = "FinanceAI:Orcamento";

    /// <summary>
    /// Teto de tokens (entrada + saída) que o agente pode consumir por família
    /// em um dia (data de negócio). 0 ou negativo desativa o limite.
    /// </summary>
    public long TokensDiariosPorFamilia { get; set; } = 2_000_000;
}

public interface IOrcamentoAgenteService
{
    /// <summary>true quando a família já atingiu o teto diário de tokens.</summary>
    Task<bool> ExcedidoAsync(Guid familiaId, CancellationToken cancellationToken);

    /// <summary>Soma o consumo de uma chamada ao provedor no dia corrente da família.</summary>
    Task RegistrarAsync(Guid familiaId, LlmUsage uso, CancellationToken cancellationToken);
}

/// <summary>
/// Orçamento diário de tokens por família (SEG-08). O consumo fica em
/// <see cref="ConsumoLlmDiario"/> (uma linha por família e dia) e é somado
/// com UPDATE atômico, para que mensagens simultâneas não percam contagem.
/// </summary>
public sealed class OrcamentoAgenteService(
    IAppDbContext db,
    IClock clock,
    IOptions<OrcamentoAgenteOptions> options,
    ILogger<OrcamentoAgenteService> logger) : IOrcamentoAgenteService
{
    public const string MensagemExcedido =
        "A família atingiu o limite diário de uso do assistente de IA. O limite é renovado amanhã; " +
        "até lá, os lançamentos e consultas continuam disponíveis pelas telas do sistema.";

    public async Task<bool> ExcedidoAsync(Guid familiaId, CancellationToken cancellationToken)
    {
        var limite = options.Value.TokensDiariosPorFamilia;
        if (limite <= 0)
            return false;

        var hoje = DataReferencia.Hoje(clock);
        var consumo = await db.ConsumosLlmDiarios.AsNoTracking()
            .IgnoreQueryFilters()
            .Where(c => c.FamiliaId == familiaId && c.Data == hoje)
            .Select(c => (long?)(c.TokensEntrada + c.TokensSaida))
            .FirstOrDefaultAsync(cancellationToken) ?? 0;

        return consumo >= limite;
    }

    public async Task RegistrarAsync(Guid familiaId, LlmUsage uso, CancellationToken cancellationToken)
    {
        if (familiaId == Guid.Empty)
            return;

        var hoje = DataReferencia.Hoje(clock);
        long entrada = Math.Max(0, uso.InputTokens);
        long saida = Math.Max(0, uso.OutputTokens);

        if (await IncrementarAsync(familiaId, hoje, entrada, saida, cancellationToken))
            return;

        db.ConsumosLlmDiarios.Add(ConsumoLlmDiario.Criar(familiaId, hoje, (int)entrada, (int)saida));
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex)
        {
            // Outra mensagem da família criou a linha do dia ao mesmo tempo: soma nela.
            logger.LogDebug(ex, "Linha de consumo diário criada em paralelo; somando na existente.");
            db.LimparChangeTracker();
            await IncrementarAsync(familiaId, hoje, entrada, saida, cancellationToken);
        }
        finally
        {
            db.LimparChangeTracker();
        }
    }

    private async Task<bool> IncrementarAsync(Guid familiaId, DateOnly dia, long entrada, long saida, CancellationToken cancellationToken)
    {
        var agora = clock.UtcNow;
        var afetadas = await db.ConsumosLlmDiarios
            .IgnoreQueryFilters()
            .Where(c => c.FamiliaId == familiaId && c.Data == dia)
            .ExecuteUpdateAsync(s => s
                .SetProperty(c => c.TokensEntrada, c => c.TokensEntrada + entrada)
                .SetProperty(c => c.TokensSaida, c => c.TokensSaida + saida)
                .SetProperty(c => c.Chamadas, c => c.Chamadas + 1)
                .SetProperty(c => c.UpdatedAtUtc, agora), cancellationToken);
        return afetadas > 0;
    }
}
