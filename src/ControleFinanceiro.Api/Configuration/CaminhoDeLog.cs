using System.Text.RegularExpressions;

namespace ControleFinanceiro.Api.Configuration;

/// <summary>
/// Caminho da requisição como vai para o log: segredos que viajam na URL (o token do convite de
/// família) são trocados por <c>***</c> (R2-BE-44).
/// </summary>
public static partial class CaminhoDeLog
{
    [GeneratedRegex("(/familias/convites/)([^/?]+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TokenDeConvite();

    public static string Mascarar(string caminho) =>
        string.IsNullOrEmpty(caminho)
            ? caminho
            // O Id do convite (rotas de administração) não é segredo; o token opaco é.
            : TokenDeConvite().Replace(caminho, m => Guid.TryParse(m.Groups[2].Value, out _) ? m.Value : m.Groups[1].Value + "***");
}
