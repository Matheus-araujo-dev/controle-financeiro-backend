using ControleFinanceiro.Application.Common.Validation;

namespace ControleFinanceiro.Application.Financeiro.Recorrencias;

/// <summary>
/// Até onde as ocorrências de uma regra de recorrência são materializadas.
/// <para>
/// Horizonte rolante: fim do mês que fica <see cref="MesesAFrente"/> meses depois de hoje. É o que
/// a criação da conta recorrente, a edição que cria a regra, o "Retomar" e a geração automática
/// (<c>RecorrenciaMensalWorker</c>, a cada 4 horas) usam; a cada mês que vira, o worker materializa
/// mais um mês.
/// </para>
/// <para>
/// Geração manual ("gerar ocorrências até a data"): pode ir além do horizonte rolante, mas nunca
/// além de <see cref="MesesMaximoGeracaoManual"/> meses (R2-BE-31) — sem teto, uma data distante
/// materializava dezenas de milhares de contas em uma única gravação.
/// </para>
/// </summary>
public static class HorizonteRecorrencia
{
    /// <summary>Meses à frente materializados automaticamente.</summary>
    public const int MesesAFrente = 6;

    /// <summary>Teto, em meses a partir de hoje, da geração manual por data.</summary>
    public const int MesesMaximoGeracaoManual = 24;

    /// <summary>Último dia do mês que fica <see cref="MesesAFrente"/> meses depois da referência.</summary>
    public static DateOnly Limite(DateOnly referencia) => FimDoMes(referencia.AddMonths(MesesAFrente));

    /// <summary>Último dia aceito pela geração manual.</summary>
    public static DateOnly LimiteGeracaoManual(DateOnly hoje) => FimDoMes(hoje.AddMonths(MesesMaximoGeracaoManual));

    /// <summary>Recusa (400) a geração manual além do teto.</summary>
    public static void ValidarGeracaoManual(DateOnly ateData, DateOnly hoje)
    {
        var limite = LimiteGeracaoManual(hoje);
        if (ateData > limite)
        {
            throw ValidationExceptionFactory.Create(
                "AteData",
                $"As ocorrências podem ser geradas até {limite:dd/MM/yyyy} ({MesesMaximoGeracaoManual} meses à frente).");
        }
    }

    private static DateOnly FimDoMes(DateOnly data) =>
        new(data.Year, data.Month, DateTime.DaysInMonth(data.Year, data.Month));
}
