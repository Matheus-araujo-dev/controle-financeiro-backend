using ControleFinanceiro.Application.Financeiro.Importacao;
using FluentAssertions;

namespace ControleFinanceiro.Application.Tests.Financeiro.Importacao;

public sealed class ValorMonetarioParserTests
{
    [Theory]
    [InlineData("35.90", "35.90")]
    [InlineData("35,90", "35.90")]
    [InlineData("1234.56", "1234.56")]
    [InlineData("1,234.56", "1234.56")]
    [InlineData("1.234,56", "1234.56")]
    [InlineData("1.234.567,89", "1234567.89")]
    [InlineData("-150.50", "-150.50")]
    [InlineData("-150,50", "-150.50")]
    [InlineData("R$ 1.234", "1234")]
    [InlineData("12,5", "12.5")]
    [InlineData("0,00", "0")]
    [InlineData("45", "45")]
    public void TryParse_DeveDecidirODecimalPeloUltimoSeparador(string bruto, string esperado)
    {
        ValorMonetarioParser.TryParse(bruto, out var valor).Should().BeTrue();
        valor.Should().Be(decimal.Parse(esperado, System.Globalization.CultureInfo.InvariantCulture));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("abc")]
    [InlineData("12.34.56,7,8x")]
    public void TryParse_ComTextoInvalido_DeveRetornarFalso(string? bruto)
    {
        ValorMonetarioParser.TryParse(bruto, out _).Should().BeFalse();
    }
}
