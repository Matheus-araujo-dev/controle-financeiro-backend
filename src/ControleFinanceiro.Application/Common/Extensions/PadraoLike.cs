namespace ControleFinanceiro.Application.Common.Extensions;

/// <summary>
/// Monta padrões de LIKE a partir do texto digitado, tratando <c>%</c>, <c>_</c> e
/// <c>\</c> como literais (SEG-35). Use com <c>EF.Functions.Like(campo, padrao, PadraoLike.Escape)</c>.
/// </summary>
public static class PadraoLike
{
    public const string Escape = "\\";

    public static string Contem(string termo) => $"%{Escapar(termo.Trim().ToLowerInvariant())}%";

    public static string Escapar(string texto) =>
        texto.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");
}
