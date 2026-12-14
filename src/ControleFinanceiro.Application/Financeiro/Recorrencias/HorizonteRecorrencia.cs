using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.Common.Validation;
using ControleFinanceiro.Domain.Identidade;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Application.Financeiro.Recorrencias;

/// <summary>
/// Configuração de horizonte da família: meses à frente ou "gerar todas" (até o teto fixo).
/// </summary>
public sealed record ConfiguracaoHorizonteRecorrencia(int Meses, bool GerarTodas)
{
    public static readonly ConfiguracaoHorizonteRecorrencia Padrao =
        new(Familia.HorizonteRecorrenciaMesesPadrao, false);

    /// <summary>Meses realmente materializados à frente de hoje.</summary>
    public int MesesEfetivos => GerarTodas ? HorizonteRecorrencia.MesesTetoGerarTodas : Meses;

    /// <summary>Teto, em meses a partir de hoje, da geração manual por data.</summary>
    public int MesesMaximoGeracaoManual =>
        Math.Max(HorizonteRecorrencia.MesesMaximoGeracaoManual, MesesEfetivos);
}

/// <summary>
/// Até onde as ocorrências de uma regra de recorrência são materializadas.
/// <para>
/// Horizonte rolante, configurável por família (<see cref="Familia.HorizonteRecorrenciaMeses"/>,
/// padrão <see cref="MesesAFrente"/>): fim do mês que fica N meses depois de hoje. É o que a
/// criação da conta recorrente, a edição que cria a regra, o "Retomar", a conciliação de fatura e
/// a geração automática (<c>RecorrenciaMensalWorker</c>, a cada 4 horas) usam; a cada mês que
/// vira, o worker materializa mais um mês.
/// </para>
/// <para>
/// "Gerar todas" (<see cref="Familia.GerarTodasOcorrenciasRecorrencia"/>): gera até a data fim da
/// regra, mas nunca além de <see cref="MesesTetoGerarTodas"/> meses a partir de hoje — regra sem
/// data fim (ou com data fim distante) fica nesse teto e continua rolando mês a mês. Sem o teto, uma
/// regra sem fim materializaria um número ilimitado de contas.
/// </para>
/// <para>
/// Geração manual ("gerar ocorrências até a data"): pode ir além do horizonte rolante, mas nunca
/// além de <see cref="MesesMaximoGeracaoManual"/> meses (R2-BE-31), ou do teto de "gerar todas"
/// quando a família usa esse modo.
/// </para>
/// </summary>
public static class HorizonteRecorrencia
{
    /// <summary>Meses à frente materializados quando a família não configurou outro valor.</summary>
    public const int MesesAFrente = Familia.HorizonteRecorrenciaMesesPadrao;

    /// <summary>Teto, em meses a partir de hoje, da geração manual por data.</summary>
    public const int MesesMaximoGeracaoManual = 24;

    /// <summary>Teto fixo do modo "gerar todas", em meses a partir de hoje (5 anos).</summary>
    public const int MesesTetoGerarTodas = 60;

    /// <summary>Último dia do mês que fica <see cref="MesesAFrente"/> meses depois da referência.</summary>
    public static DateOnly Limite(DateOnly referencia) => Limite(referencia, ConfiguracaoHorizonteRecorrencia.Padrao);

    /// <summary>Último dia do mês do horizonte da família a partir da referência.</summary>
    public static DateOnly Limite(DateOnly referencia, ConfiguracaoHorizonteRecorrencia configuracao) =>
        FimDoMes(referencia.AddMonths(configuracao.MesesEfetivos));

    /// <summary>Último dia aceito pela geração manual.</summary>
    public static DateOnly LimiteGeracaoManual(DateOnly hoje) =>
        LimiteGeracaoManual(hoje, ConfiguracaoHorizonteRecorrencia.Padrao);

    /// <summary>Último dia aceito pela geração manual na configuração da família.</summary>
    public static DateOnly LimiteGeracaoManual(DateOnly hoje, ConfiguracaoHorizonteRecorrencia configuracao) =>
        FimDoMes(hoje.AddMonths(configuracao.MesesMaximoGeracaoManual));

    /// <summary>Recusa (400) a geração manual além do teto.</summary>
    public static void ValidarGeracaoManual(DateOnly ateData, DateOnly hoje) =>
        ValidarGeracaoManual(ateData, hoje, ConfiguracaoHorizonteRecorrencia.Padrao);

    /// <summary>Recusa (400) a geração manual além do teto da família.</summary>
    public static void ValidarGeracaoManual(DateOnly ateData, DateOnly hoje, ConfiguracaoHorizonteRecorrencia configuracao)
    {
        var limite = LimiteGeracaoManual(hoje, configuracao);
        if (ateData > limite)
        {
            throw ValidationExceptionFactory.Create(
                "AteData",
                $"As ocorrências podem ser geradas até {limite:dd/MM/yyyy} ({configuracao.MesesMaximoGeracaoManual} meses à frente).");
        }
    }

    /// <summary>
    /// Configuração da família do workspace corrente. Sem workspace (ou família não encontrada)
    /// vale o padrão.
    /// </summary>
    public static async Task<ConfiguracaoHorizonteRecorrencia> ObterConfiguracaoAsync(
        IAppDbContext dbContext, CancellationToken cancellationToken)
    {
        var familiaId = dbContext.WorkspaceCorrente;
        if (familiaId is null || familiaId == Guid.Empty)
        {
            return ConfiguracaoHorizonteRecorrencia.Padrao;
        }

        var configuracao = await dbContext.Familias.AsNoTracking()
            .Where(f => f.Id == familiaId.Value)
            .Select(f => new { f.HorizonteRecorrenciaMeses, f.GerarTodasOcorrenciasRecorrencia })
            .FirstOrDefaultAsync(cancellationToken);

        return configuracao is null
            ? ConfiguracaoHorizonteRecorrencia.Padrao
            : new ConfiguracaoHorizonteRecorrencia(
                configuracao.HorizonteRecorrenciaMeses, configuracao.GerarTodasOcorrenciasRecorrencia);
    }

    /// <summary>Horizonte rolante da família do workspace corrente.</summary>
    public static async Task<DateOnly> LimiteDaFamiliaAsync(
        IAppDbContext dbContext, DateOnly referencia, CancellationToken cancellationToken) =>
        Limite(referencia, await ObterConfiguracaoAsync(dbContext, cancellationToken));

    private static DateOnly FimDoMes(DateOnly data) =>
        new(data.Year, data.Month, DateTime.DaysInMonth(data.Year, data.Month));
}
