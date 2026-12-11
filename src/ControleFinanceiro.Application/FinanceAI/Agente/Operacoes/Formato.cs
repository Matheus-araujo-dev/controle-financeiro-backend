using System.Globalization;

namespace ControleFinanceiro.Application.FinanceAI.Agente.Operacoes;

/// <summary>Formatação pt-BR usada nos resumos de confirmação.</summary>
public static class Formato
{
    private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");

    public static string Moeda(decimal valor) => valor.ToString("C2", PtBr);

    public static string Data(DateOnly data) => data.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);

    public static string SimNao(bool valor) => valor ? "sim" : "não";
}
