using ControleFinanceiro.Domain.Financeiro;
using FluentAssertions;

namespace ControleFinanceiro.Domain.Tests.Financeiro;

public sealed class FaturaCartaoCompetenciaTests
{
    [Theory]
    [InlineData(2026, 4, 5, 8, 20, "2026-04", 2026, 4, 8, 2026, 4, 20)]
    [InlineData(2026, 4, 9, 8, 20, "2026-05", 2026, 5, 8, 2026, 5, 20)]
    [InlineData(2026, 4, 26, 25, 5, "2026-05", 2026, 5, 25, 2026, 6, 5)]
    [InlineData(2026, 9, 13, 11, 20, "2026-10", 2026, 10, 11, 2026, 10, 20)]
    public void Calcular_DeveDeterminarCompetenciaFechamentoEVencimento(
        int anoCompra,
        int mesCompra,
        int diaCompra,
        int diaFechamento,
        int diaVencimento,
        string competenciaEsperada,
        int anoFechamento,
        int mesFechamento,
        int diaFechamentoEsperado,
        int anoVencimento,
        int mesVencimento,
        int diaVencimentoEsperado)
    {
        var resultado = FaturaCartaoCompetencia.Calcular(
            new DateOnly(anoCompra, mesCompra, diaCompra),
            diaFechamento,
            diaVencimento);

        resultado.Competencia.Should().Be(competenciaEsperada);
        resultado.DataFechamento.Should().Be(new DateOnly(anoFechamento, mesFechamento, diaFechamentoEsperado));
        resultado.DataVencimento.Should().Be(new DateOnly(anoVencimento, mesVencimento, diaVencimentoEsperado));
    }

    [Theory]
    [InlineData(2026, 4, 15, 5, 15, "2026-04", 2026, 4, 5)]
    [InlineData(2026, 5, 5, 25, 5, "2026-04", 2026, 4, 25)]
    public void CalcularPorDataVencimento_DeveDeterminarCompetenciaDaFatura(
        int anoVencimento,
        int mesVencimento,
        int diaVencimentoReal,
        int diaFechamento,
        int diaVencimentoConfigurado,
        string competenciaEsperada,
        int anoFechamento,
        int mesFechamento,
        int diaFechamentoEsperado)
    {
        var resultado = FaturaCartaoCompetencia.CalcularPorDataVencimento(
            new DateOnly(anoVencimento, mesVencimento, diaVencimentoReal),
            diaFechamento,
            diaVencimentoConfigurado);

        resultado.Competencia.Should().Be(competenciaEsperada);
        resultado.DataFechamento.Should().Be(new DateOnly(anoFechamento, mesFechamento, diaFechamentoEsperado));
        resultado.DataVencimento.Should().Be(new DateOnly(anoVencimento, mesVencimento, diaVencimentoReal));
    }

    [Fact]
    public void Calcular_FechamentoDia30EmFevereiro_CompraNoDiaDoFechamentoEfetivoVaiParaProximaFatura()
    {
        // INT-23: em fevereiro o fechamento efetivo é 28/02; a compra no dia do fechamento segue a regra
        // de qualquer outro mês e vai para a fatura seguinte.
        var resultado = FaturaCartaoCompetencia.Calcular(new DateOnly(2026, 2, 28), 30, 10);

        resultado.Competencia.Should().Be("2026-03");
        resultado.DataFechamento.Should().Be(new DateOnly(2026, 3, 30));
    }

    [Fact]
    public void Calcular_FechamentoDia30EmFevereiro_CompraAntesDoFechamentoEfetivoFicaNaFaturaDoMes()
    {
        var resultado = FaturaCartaoCompetencia.Calcular(new DateOnly(2026, 2, 27), 30, 10);

        resultado.Competencia.Should().Be("2026-02");
        resultado.DataFechamento.Should().Be(new DateOnly(2026, 2, 28));
    }

    [Fact]
    public void Calcular_Fechamento28Vencimento30_FaturaDeFevereiroVenceEmMarcoSemColidirComAFaturaDeMarco()
    {
        // INT-23: vencimento (30) maior que fechamento (28) => vence no próprio mês da competência,
        // mesmo quando o dia 30 não existe (fevereiro): 28/02, e não 30/03 (que é da fatura de março).
        var fevereiro = FaturaCartaoCompetencia.Calcular(new DateOnly(2026, 2, 10), 28, 30);
        var marco = FaturaCartaoCompetencia.Calcular(new DateOnly(2026, 3, 10), 28, 30);

        fevereiro.Competencia.Should().Be("2026-02");
        fevereiro.DataVencimento.Should().Be(new DateOnly(2026, 2, 28));
        marco.DataVencimento.Should().Be(new DateOnly(2026, 3, 30));
        FaturaCartaoCompetencia.CalcularPorDataVencimento(fevereiro.DataVencimento, 28, 30).Competencia.Should().Be("2026-02");
    }
}
