using System.Text.RegularExpressions;
using FluentAssertions;

namespace ControleFinanceiro.Api.Tests.Smoke;

/// <summary>LOG-33: nenhum literal do código-fonte pode estar com encoding corrompido (mojibake ou U+FFFD).</summary>
public sealed class CodigoFonteEncodingTests
{
    private static readonly Regex Corrompido = new("Ã[ -¿]|â€|�", RegexOptions.Compiled);

    [Fact]
    public void CodigoFonte_NaoTemTextoComEncodingCorrompido()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "ControleFinanceiro.sln")))
            root = root.Parent;
        root.Should().NotBeNull("a raiz do repositório precisa ser encontrada");

        var separador = Path.DirectorySeparatorChar;
        var ocorrencias = Directory
            .EnumerateFiles(Path.Combine(root!.FullName, "src"), "*.*", SearchOption.AllDirectories)
            .Where(f => f.EndsWith(".cs", StringComparison.Ordinal) || f.EndsWith(".json", StringComparison.Ordinal))
            .Where(f => !f.Contains($"{separador}obj{separador}") && !f.Contains($"{separador}bin{separador}"))
            .SelectMany(f => File.ReadLines(f)
                .Select((linha, indice) => (Arquivo: f, Linha: indice + 1, Texto: linha))
                .Where(x => Corrompido.IsMatch(x.Texto)))
            .Select(x => $"{Path.GetRelativePath(root.FullName, x.Arquivo)}:{x.Linha}")
            .ToList();

        ocorrencias.Should().BeEmpty();
    }
}
