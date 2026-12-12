using ControleFinanceiro.Domain.Financeiro;
using FluentAssertions;

namespace ControleFinanceiro.Domain.Tests.Financeiro;

public sealed class CalculoFinanceiroTests
{
    [Fact]
    public void ValorLiquido_SemDescontoNemAcrescimo_RetornaOriginal()
    {
        CalculoFinanceiro.ValorLiquido(100m, 0m, 0m, 0m).Should().Be(100m);
    }

    [Fact]
    public void ValorLiquido_ComDescontoJurosMulta_CalculaCorretamente()
    {
        CalculoFinanceiro.ValorLiquido(100m, 10m, 5m, 3m).Should().Be(98m);
    }

    [Fact]
    public void ValorLiquido_ArredondaDuasCasas_AwayFromZero()
    {
        CalculoFinanceiro.ValorLiquido(100m, 0m, 0.005m, 0m).Should().Be(100.01m);
    }

    [Fact]
    public void ValorLiquido_DescontoMaiorQueOriginal_RetornaNegativo()
    {
        CalculoFinanceiro.ValorLiquido(50m, 80m, 0m, 0m).Should().Be(-30m);
    }

    [Fact]
    public void ValorLiquido_TodosZeros_RetornaZero()
    {
        CalculoFinanceiro.ValorLiquido(0m, 0m, 0m, 0m).Should().Be(0m);
    }

    [Fact]
    public void Arredondar_UsaAwayFromZero()
    {
        // INT-45: arredondamento único (AwayFromZero), não o bancário.
        CalculoFinanceiro.Arredondar(10.005m).Should().Be(10.01m);
        CalculoFinanceiro.Arredondar(-10.005m).Should().Be(-10.01m);
    }

    [Fact]
    public void ValorLiquido_CalculaComComponentesJaArredondados()
    {
        // 10,004 − 0,004 => componentes 10,00 e 0,00 => líquido 10,00 (antes: 10,00 vindo de 10,000, ok)
        // 0,005 + 0,005 => componentes 0,01 e 0,01 => líquido 0,02 (antes: 0,01)
        CalculoFinanceiro.ValorLiquido(0.005m, 0m, 0.005m, 0m).Should().Be(0.02m);
    }
}
