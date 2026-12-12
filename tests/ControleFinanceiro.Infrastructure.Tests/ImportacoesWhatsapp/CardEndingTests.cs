using ControleFinanceiro.Infrastructure.ImportacoesWhatsapp;
using FluentAssertions;

namespace ControleFinanceiro.Infrastructure.Tests.ImportacoesWhatsapp;

public sealed class CardEndingTests
{
    [Theory]
    [InlineData("XXXX.XXXX.XXXX.1111", "1111")]
    [InlineData("**** 4835", "4835")]
    [InlineData("xxxx xxxx xxxx 2892", "2892")]
    [InlineData("FINAL 7950", "7950")]
    [InlineData("2026", null)]
    [InlineData("Vencimento 12/04/2026", null)]
    [InlineData("PEDIDO 30748782", null)]
    public void TryParseCardEnding_SoAceitaFinalMascarado(string token, string? esperado)
    {
        CardInvoiceTextNormalizer.TryParseCardEnding(token).Should().Be(esperado);
    }
}
