using System.IO.Compression;
using System.Text;
using ControleFinanceiro.Infrastructure.ImportacoesWhatsapp;
using FluentAssertions;

namespace ControleFinanceiro.Infrastructure.Tests.ImportacoesWhatsapp;

/// <summary>LOG-22: PDFs comuns (emoji no CMap, escapes octais altos, parênteses abertos) e streams gigantes não derrubam a extração.</summary>
public sealed class PdfTextTokenizerRobustezTests
{
    private static byte[] Pdf(params string[] streams)
    {
        var sb = new StringBuilder("%PDF-1.4\n");
        foreach (var s in streams)
            sb.Append("1 0 obj\n<< >>\nstream\n").Append(s).Append("\nendstream\nendobj\n");
        return Encoding.Latin1.GetBytes(sb.ToString());
    }

    [Fact]
    public void CMapComParSubstitutoEAlvoImpar_NaoLanca()
    {
        var cmap = "/CIDInit begincmap\n1 beginbfchar\n<0001><D83DDE00>\n<0002><0041>\n<0003><00410>\nendbfchar\n1 beginbfrange\n<0010><0012><D800>\nendbfrange\nendcmap";
        var conteudo = "BT (\u0000\u0001\u0000\u0002) Tj ET";

        var tokens = PdfTextTokenizer.ExtractTokens(Pdf(cmap, conteudo));

        tokens.Should().ContainSingle().Which.Should().Be("\U0001F600A");
    }

    [Fact]
    public void EscapeOctalAcimaDe255_NaoLanca()
    {
        var tokens = PdfTextTokenizer.ExtractTokens(Pdf("BT (A\\777B) Tj ET"));

        tokens.Should().ContainSingle().Which.Should().StartWith("A").And.EndWith("B");
    }

    [Fact]
    public void ParentesesSemFechamento_TerminaRapido()
    {
        var conteudo = "BT (ok) Tj ET " + new string('(', 200_000);

        var inicio = DateTime.UtcNow;
        var tokens = PdfTextTokenizer.ExtractTokens(Pdf(conteudo));

        tokens.Should().Equal("ok");
        (DateTime.UtcNow - inicio).Should().BeLessThan(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public void StreamQueDescomprimeAlemDoLimite_EIgnorado()
    {
        byte[] comprimido;
        using (var saida = new MemoryStream())
        {
            using (var zlib = new ZLibStream(saida, CompressionLevel.SmallestSize, leaveOpen: true))
            {
                var bloco = new byte[1024 * 1024];
                for (var i = 0; i < PdfTextTokenizer.LimiteDescompressaoBytes / bloco.Length + 2; i++)
                    zlib.Write(bloco);
            }
            comprimido = saida.ToArray();
        }

        var pdf = Encoding.Latin1.GetBytes("%PDF-1.4\n1 0 obj\n<< >>\nstream\n")
            .Concat(comprimido)
            .Concat(Encoding.Latin1.GetBytes("\nendstream\nendobj\n2 0 obj\n<< >>\nstream\nBT (depois) Tj ET\nendstream\nendobj\n"))
            .ToArray();

        PdfTextTokenizer.ExtractTokens(pdf).Should().Equal("depois");
    }

    [Fact]
    public void FaturaComDataInvalida_NaoLanca()
    {
        var tokens = new[] { "BRADESCO", "Data: 45/67/2026", "VENCIMENTO", "45/67", "31/02", "COMPRA", "R$ 10,00" };

        var acao = () => CardInvoiceTextNormalizer.TryNormalize(tokens, out _);

        acao.Should().NotThrow();
    }
}
