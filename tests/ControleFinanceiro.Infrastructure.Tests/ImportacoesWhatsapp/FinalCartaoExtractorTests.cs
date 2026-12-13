using ControleFinanceiro.Infrastructure.ImportacoesWhatsapp;
using FluentAssertions;

namespace ControleFinanceiro.Infrastructure.Tests.ImportacoesWhatsapp;

public sealed class FinalCartaoExtractorTests
{
    [Theory]
    [InlineData("XXXX.XXXX.XXXX.1111", "1111")]
    [InlineData("Cartão **** **** **** 4242", "4242")]
    [InlineData("•••• 9876 - VISA", "9876")]
    [InlineData("Cartão final 5555", "5555")]
    [InlineData("FINAL: 3210", "3210")]
    public void Extrair_ReconheceMascaraOuFinal(string texto, string esperado)
    {
        FinalCartaoExtractor.Extrair([texto]).Should().Equal(esperado);
    }

    [Theory]
    [InlineData("Vencimento 20/04/2026")]
    [InlineData("Total R$ 1234,56")]
    [InlineData("Protocolo 12345678")]
    public void Extrair_NumeroQualquerNaoEFinalDeCartao(string texto)
    {
        FinalCartaoExtractor.Extrair([texto]).Should().BeEmpty();
    }

    [Fact]
    public void Extrair_VariosCartoesNaMesmaFatura_SemRepetir()
    {
        FinalCartaoExtractor.Extrair(["XXXX.XXXX.XXXX.1111", "titular **** 1111", "adicional **** 2222"])
            .Should().Equal("1111", "2222");
    }
}
