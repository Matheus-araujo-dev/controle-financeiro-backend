using System.Globalization;

namespace ControleFinanceiro.Domain.Financeiro;

/// <summary>
/// Mês de referência no formato "yyyy-MM" (ARQ-12). Concentra a validação e a aritmética de
/// competência usadas por fatura de cartão, fechamento mensal e metas de orçamento.
/// </summary>
public readonly record struct Competencia
{
    public Competencia(int ano, int mes)
    {
        if (ano is < 1 or > 9999)
            throw new ArgumentOutOfRangeException(nameof(ano), "Ano da competência inválido.");
        if (mes is < 1 or > 12)
            throw new ArgumentOutOfRangeException(nameof(mes), "Mês da competência deve ficar entre 1 e 12.");

        Ano = ano;
        Mes = mes;
    }

    public int Ano { get; }

    public int Mes { get; }

    public DateOnly PrimeiroDia => new(Ano, Mes, 1);

    public DateOnly UltimoDia => PrimeiroDia.AddMonths(1).AddDays(-1);

    public static Competencia De(DateOnly data) => new(data.Year, data.Month);

    public Competencia Proxima() => AdicionarMeses(1);

    public Competencia AdicionarMeses(int meses) => De(PrimeiroDia.AddMonths(meses));

    public static bool TryParse(string? valor, out Competencia competencia)
    {
        competencia = default;
        if (string.IsNullOrWhiteSpace(valor)
            || !DateOnly.TryParseExact($"{valor.Trim()}-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var data))
        {
            return false;
        }

        competencia = De(data);
        return true;
    }

    public static Competencia Parse(string? valor, string nomeParametro = "competencia") =>
        TryParse(valor, out var competencia)
            ? competencia
            : throw new ArgumentException("Competência inválida. Use o formato yyyy-MM.", nomeParametro);

    public override string ToString() => $"{Ano:D4}-{Mes:D2}";
}
