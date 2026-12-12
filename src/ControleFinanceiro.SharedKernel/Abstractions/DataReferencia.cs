namespace ControleFinanceiro.SharedKernel.Abstractions;

/// <summary>
/// Fonte única do "hoje" e do "agora" de negócio: sempre no fuso de Brasília,
/// a partir do <see cref="IClock"/>. Carimbos técnicos (CriadoEm, auditoria,
/// expiração de token, cache) continuam em UTC e não passam por aqui.
/// </summary>
public static class DataReferencia
{
    private static readonly string[] IdsFuso = ["America/Sao_Paulo", "E. South America Standard Time"];

    // Brasil sem horário de verão desde 2019: UTC-3 fixo é o que vale quando o
    // container não tem tzdata (ou roda com globalização invariante).
    private static readonly TimeSpan DeslocamentoPadrao = TimeSpan.FromHours(-3);

    private static readonly TimeZoneInfo? FusoBrasilia = ResolverFuso();

    /// <summary>Data corrente em Brasília.</summary>
    public static DateOnly Hoje(IClock clock) => DateOnly.FromDateTime(Agora(clock));

    /// <summary>Data e hora correntes em Brasília (Kind = Unspecified).</summary>
    public static DateTime Agora(IClock clock) => ParaBrasilia(clock.UtcNow);

    /// <summary>Converte um instante UTC para a data e hora de Brasília.</summary>
    public static DateTime ParaBrasilia(DateTime utc)
    {
        var instante = DateTime.SpecifyKind(utc, DateTimeKind.Utc);
        var local = FusoBrasilia is null
            ? instante.Add(DeslocamentoPadrao)
            : TimeZoneInfo.ConvertTimeFromUtc(instante, FusoBrasilia);
        return DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
    }

    private static TimeZoneInfo? ResolverFuso()
    {
        foreach (var id in IdsFuso)
        {
            try
            {
                var fuso = TimeZoneInfo.FindSystemTimeZoneById(id);
                // Sem tzdata, alguns ambientes devolvem um fuso "vazio" igual a UTC.
                if (fuso.BaseUtcOffset == DeslocamentoPadrao)
                {
                    return fuso;
                }
            }
            catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException)
            {
                // tenta o próximo identificador
            }
        }

        return null;
    }
}
