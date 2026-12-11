using ControleFinanceiro.Application.Financeiro.Importacao;
using FluentAssertions;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

namespace ControleFinanceiro.Application.Tests.Financeiro.Importacao;

public sealed class PdfFaturaParserTests
{
    [Fact]
    public void Parse_ComValoresPtBr_DeveLerMilharEDecimal()
    {
        var resultado = PdfFaturaParser.Parse(CriarPdf(
            "01/06/2026 MERCADO 1.234,56",
            "02/06/2026 PADARIA 35,90"));

        resultado.Itens.Select(i => i.Valor).Should().Equal(1234.56m, 35.90m);
    }

    [Fact]
    public void Parse_ComValoresEnUs_NaoDeveDescartarNemMultiplicarPorCem()
    {
        var resultado = PdfFaturaParser.Parse(CriarPdf(
            "01/06/2026 MERCADO 1,234.56",
            "02/06/2026 PADARIA 35.90"));

        resultado.Itens.Select(i => i.Valor).Should().Equal(1234.56m, 35.90m);
    }

    [Fact]
    public void Parse_ComValorEmReaisEValorOriginalEmDolar_DevePreferirOValorPtBr()
    {
        var resultado = PdfFaturaParser.Parse(CriarPdf("03/06/2026 LOJA GRINGA 65,20 USD 12.34"));

        resultado.Itens.Should().ContainSingle().Which.Valor.Should().Be(65.20m);
    }

    private static MemoryStream CriarPdf(params string[] linhas)
    {
        var builder = new PdfDocumentBuilder();
        var font = builder.AddStandard14Font(Standard14Font.Helvetica);
        var page = builder.AddPage(PageSize.A4);
        for (var n = 0; n < linhas.Length; n++)
            page.AddText(linhas[n], 10, new PdfPoint(40, 800 - n * 15), font);
        return new MemoryStream(builder.Build());
    }
}
