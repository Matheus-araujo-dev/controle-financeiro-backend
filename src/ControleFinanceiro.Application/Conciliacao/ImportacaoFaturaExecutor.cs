using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Domain.Conciliacao;
using ControleFinanceiro.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ControleFinanceiro.Application.Conciliacao;

public sealed class ImportacaoFaturaExecutorOptions
{
    /// <summary>Quantos arquivos são processados ao mesmo tempo (leitura e OCR pesam em CPU e memória).</summary>
    public int MaximoSimultaneos { get; set; } = 2;

    /// <summary>
    /// Depois desse tempo sem terminar, o processamento é dado como interrompido (servidor reiniciado)
    /// e o envio volta a ser assumido.
    /// </summary>
    public TimeSpan ValidadeDoProcessamento { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>Intervalo de varredura da fila quando não chega aviso de novo envio.</summary>
    public TimeSpan Intervalo { get; set; } = TimeSpan.FromSeconds(5);
}

/// <summary>
/// Fila durável da importação de fatura: os envios em "processando" ficam no banco, então o que estava
/// na fila (ou pela metade) quando o servidor caiu é retomado na subida seguinte. Cada envio roda num
/// escopo próprio, no workspace da sua família, e no máximo
/// <see cref="ImportacaoFaturaExecutorOptions.MaximoSimultaneos"/> rodam ao mesmo tempo.
/// </summary>
public sealed class ImportacaoFaturaExecutor(
    IServiceScopeFactory scopeFactory,
    IClock clock,
    ILogger<ImportacaoFaturaExecutor> logger,
    IOptions<ImportacaoFaturaExecutorOptions>? options = null)
{
    private const int TamanhoDoLote = 20;

    private readonly ImportacaoFaturaExecutorOptions _options = Normalizar(options?.Value ?? new ImportacaoFaturaExecutorOptions());

    /// <summary>Valor de configuração fora da faixa não derruba nem trava o trabalhador: volta para o limite.</summary>
    public static ImportacaoFaturaExecutorOptions Normalizar(ImportacaoFaturaExecutorOptions opcoes) => new()
    {
        MaximoSimultaneos = Math.Clamp(opcoes.MaximoSimultaneos, 1, 8),
        ValidadeDoProcessamento = opcoes.ValidadeDoProcessamento < TimeSpan.FromMinutes(1)
            ? TimeSpan.FromMinutes(1)
            : opcoes.ValidadeDoProcessamento,
        Intervalo = opcoes.Intervalo < TimeSpan.FromSeconds(1) ? TimeSpan.FromSeconds(1) : opcoes.Intervalo
    };
    private readonly SemaphoreSlim _sinal = new(0, 1);
    private int _emExecucao;
    private int _picoEmExecucao;

    public TimeSpan Intervalo => _options.Intervalo;

    /// <summary>Maior número de envios processados ao mesmo tempo desde a subida (diagnóstico e testes).</summary>
    public int PicoEmExecucao => Volatile.Read(ref _picoEmExecucao);

    /// <summary>Acorda o trabalhador: há envio novo na fila.</summary>
    public void Sinalizar()
    {
        try
        {
            _sinal.Release();
        }
        catch (SemaphoreFullException)
        {
            // Já há um aviso pendente.
        }
    }

    /// <summary>Espera um aviso de novo envio ou o intervalo de varredura, o que vier primeiro.</summary>
    public Task AguardarSinalAsync(CancellationToken ct) => _sinal.WaitAsync(_options.Intervalo, ct);

    /// <summary>Processa o que está na fila agora. Devolve quantos envios foram assumidos.</summary>
    public async Task<int> ProcessarPendentesAsync(CancellationToken ct)
    {
        var total = 0;
        var jaVistos = new HashSet<Guid>();
        while (!ct.IsCancellationRequested)
        {
            var limite = clock.UtcNow - _options.ValidadeDoProcessamento;
            List<(Guid Id, Guid FamiliaId)> pendentes;
            await using (var escopo = scopeFactory.CreateAsyncScope())
            {
                var db = escopo.ServiceProvider.GetRequiredService<IAppDbContext>();
                // Sem filtro de família de propósito: é a descoberta da fila, que só lê id e família;
                // cada envio é processado depois num escopo restrito ao seu workspace.
                var linhas = await db.ImportacoesFatura.IgnoreQueryFilters().AsNoTracking()
                    .Where(x => x.Status == StatusImportacaoFatura.Processando
                        && (x.ProcessandoDesdeUtc == null || x.ProcessandoDesdeUtc < limite))
                    .OrderBy(x => x.CreatedAtUtc)
                    .Select(x => new { x.Id, x.FamiliaId })
                    .Take(TamanhoDoLote + jaVistos.Count)
                    .ToListAsync(ct);
                pendentes = linhas.Where(x => !jaVistos.Contains(x.Id)).Take(TamanhoDoLote).Select(x => (x.Id, x.FamiliaId)).ToList();
            }

            if (pendentes.Count == 0) break;
            foreach (var (id, _) in pendentes) jaVistos.Add(id);

            using var simultaneos = new SemaphoreSlim(Math.Max(1, _options.MaximoSimultaneos));
            await Task.WhenAll(pendentes.Select(p => ProcessarUmaAsync(p.Id, p.FamiliaId, simultaneos, ct)));
            total += pendentes.Count;
        }

        return total;
    }

    /// <summary>Encerra, em todas as famílias, os envios "aguardando" abandonados.</summary>
    public async Task ExpirarAguardandoAsync(CancellationToken ct)
    {
        var limite = clock.UtcNow - ImportacaoFaturaAppService.ValidadeAguardando;
        List<Guid> familias;
        await using (var escopo = scopeFactory.CreateAsyncScope())
        {
            var db = escopo.ServiceProvider.GetRequiredService<IAppDbContext>();
            // Sem filtro de família: só descobre quais workspaces têm envio vencido.
            familias = await db.ImportacoesFatura.IgnoreQueryFilters().AsNoTracking()
                .Where(x => (x.Status == StatusImportacaoFatura.AguardandoCartao || x.Status == StatusImportacaoFatura.AguardandoSenha)
                    && x.UpdatedAtUtc < limite)
                .Select(x => x.FamiliaId).Distinct().ToListAsync(ct);
        }

        foreach (var familiaId in familias)
        {
            await using var escopo = scopeFactory.CreateAsyncScope();
            var dbExpiracao = escopo.ServiceProvider.GetRequiredService<IAppDbContext>();
            dbExpiracao.DefinirWorkspaceCorrente(familiaId);
            dbExpiracao.DefinirOrigemAuditoria(ControleFinanceiro.SharedKernel.Common.OrigemAuditoria.ImportacaoFatura);
            await escopo.ServiceProvider.GetRequiredService<ImportacaoFaturaAppService>().ExpirarAguardandoAsync(ct);
        }
    }

    private async Task ProcessarUmaAsync(Guid id, Guid familiaId, SemaphoreSlim simultaneos, CancellationToken ct)
    {
        await simultaneos.WaitAsync(ct);
        var emExecucao = Interlocked.Increment(ref _emExecucao);
        int pico;
        while (emExecucao > (pico = Volatile.Read(ref _picoEmExecucao)))
            Interlocked.CompareExchange(ref _picoEmExecucao, emExecucao, pico);
        try
        {
            await using var escopo = scopeFactory.CreateAsyncScope();
            var db = escopo.ServiceProvider.GetRequiredService<IAppDbContext>();
            db.DefinirWorkspaceCorrente(familiaId);
            db.DefinirOrigemAuditoria(ControleFinanceiro.SharedKernel.Common.OrigemAuditoria.ImportacaoFatura);
            await escopo.ServiceProvider.GetRequiredService<ImportacaoFaturaAppService>()
                .ProcessarAsync(id, _options.ValidadeDoProcessamento, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // O envio continua em "processando" e é assumido de novo quando o prazo vencer.
            logger.LogError(ex, "Falha ao processar a importação de fatura {ImportacaoId}.", id);
        }
        finally
        {
            Interlocked.Decrement(ref _emExecucao);
            simultaneos.Release();
        }
    }
}
