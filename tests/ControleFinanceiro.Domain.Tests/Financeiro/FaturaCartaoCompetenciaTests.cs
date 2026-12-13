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

/// <summary>TST-06: fronteiras de competência (dia do fechamento, virada de ano, meses curtos).</summary>
public sealed class FaturaCartaoCompetenciaFronteirasTests
{
    [Theory]
    // Compra no próprio dia do fechamento vai para a fatura seguinte.
    [InlineData("2026-04-08", 8, 20, "2026-05", "2026-05-08", "2026-05-20")]
    // Véspera do fechamento fica na fatura do mês.
    [InlineData("2026-04-07", 8, 20, "2026-04", "2026-04-08", "2026-04-20")]
    // Virada dezembro → janeiro.
    [InlineData("2026-12-15", 10, 20, "2027-01", "2027-01-10", "2027-01-20")]
    [InlineData("2026-12-26", 25, 5, "2027-01", "2027-01-25", "2027-02-05")]
    [InlineData("2026-12-20", 25, 5, "2026-12", "2026-12-25", "2027-01-05")]
    [InlineData("2026-12-31", 31, 10, "2027-01", "2027-01-31", "2027-02-10")]
    // Fechamento 31 em mês de 30 dias: fecha no dia 30 e a compra do dia 30 vai para a próxima.
    [InlineData("2026-04-30", 31, 10, "2026-05", "2026-05-31", "2026-06-10")]
    [InlineData("2026-04-29", 31, 10, "2026-04", "2026-04-30", "2026-05-10")]
    // Fechamento 29 em fevereiro de ano bissexto e de ano comum.
    [InlineData("2028-02-29", 29, 10, "2028-03", "2028-03-29", "2028-04-10")]
    [InlineData("2028-02-28", 29, 10, "2028-02", "2028-02-29", "2028-03-10")]
    [InlineData("2027-02-28", 29, 10, "2027-03", "2027-03-29", "2027-04-10")]
    // Vencimento 31 depois do fechamento, em mês curto: vence no último dia do próprio mês.
    [InlineData("2026-04-10", 20, 31, "2026-04", "2026-04-20", "2026-04-30")]
    [InlineData("2026-02-10", 20, 31, "2026-02", "2026-02-20", "2026-02-28")]
    // Vencimento igual ao fechamento: vence no mês seguinte.
    [InlineData("2026-06-01", 10, 10, "2026-06", "2026-06-10", "2026-07-10")]
    public void Calcular_Fronteiras(string compra, int fechamento, int vencimento, string competencia, string dataFechamento, string dataVencimento)
    {
        var resultado = FaturaCartaoCompetencia.Calcular(DateOnly.Parse(compra), fechamento, vencimento);

        resultado.Should().Be(new FaturaCartaoCompetencia.Resultado(competencia, DateOnly.Parse(dataFechamento), DateOnly.Parse(dataVencimento)));
    }

    [Theory]
    // Vencimento antes do fechamento: a fatura é do mês anterior, inclusive na virada do ano.
    [InlineData("2027-01-05", 25, 5, "2026-12", "2026-12-25")]
    // Fechamento 31 com fatura de fevereiro: fecha em 28/02.
    [InlineData("2026-03-10", 31, 10, "2026-02", "2026-02-28")]
    // Vencimento depois do fechamento: mesmo mês.
    [InlineData("2026-04-30", 20, 31, "2026-04", "2026-04-20")]
    [InlineData("2026-12-31", 20, 31, "2026-12", "2026-12-20")]
    // Dias iguais contam como "vence no mês seguinte".
    [InlineData("2026-05-10", 10, 10, "2026-04", "2026-04-10")]
    public void CalcularPorDataVencimento_Fronteiras(string vencimentoReal, int fechamento, int vencimento, string competencia, string dataFechamento)
    {
        var resultado = FaturaCartaoCompetencia.CalcularPorDataVencimento(DateOnly.Parse(vencimentoReal), fechamento, vencimento);

        resultado.Should().Be(new FaturaCartaoCompetencia.Resultado(competencia, DateOnly.Parse(dataFechamento), DateOnly.Parse(vencimentoReal)));
    }

    [Theory]
    [InlineData(0, 10)]
    [InlineData(32, 10)]
    [InlineData(10, 0)]
    [InlineData(10, 32)]
    public void DiasForaDoIntervalo_SaoRecusados(int fechamento, int vencimento)
    {
        var calcular = () => FaturaCartaoCompetencia.Calcular(new DateOnly(2026, 1, 1), fechamento, vencimento);
        var porVencimento = () => FaturaCartaoCompetencia.CalcularPorDataVencimento(new DateOnly(2026, 1, 1), fechamento, vencimento);

        calcular.Should().Throw<ArgumentOutOfRangeException>();
        porVencimento.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void CalcularParcela_SomaMesesNaCompetenciaENaoNaDataDaCompra()
    {
        // Somar meses à data da compra truncaria 30/01 em 28/02, que cai no dia do fechamento (28);
        // a regra soma meses à competência da primeira parcela, sem repetir nem pular fatura.
        var competencias = Enumerable.Range(0, 4)
            .Select(i => FaturaCartaoCompetencia.CalcularParcela(new DateOnly(2026, 1, 30), 28, 5, i).Competencia)
            .ToArray();

        competencias.Should().Equal("2026-02", "2026-03", "2026-04", "2026-05");
    }

    [Fact]
    public void CalcularParcela_AtravessaAViradaDoAno()
    {
        var parcelas = Enumerable.Range(0, 3)
            .Select(i => FaturaCartaoCompetencia.CalcularParcela(new DateOnly(2026, 11, 20), 10, 20, i))
            .ToArray();

        parcelas.Select(p => p.Competencia).Should().Equal("2026-12", "2027-01", "2027-02");
        parcelas[2].DataVencimento.Should().Be(new DateOnly(2027, 2, 20));
        var negativa = () => FaturaCartaoCompetencia.CalcularParcela(new DateOnly(2026, 11, 20), 10, 20, -1);
        negativa.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Theory]
    [InlineData("2026-02-28", 1, 31, "2026-03-31")]
    [InlineData("2026-01-31", 1, 31, "2026-02-28")]
    [InlineData("2026-11-30", 2, 30, "2027-01-30")]
    // Base fora do dia do cartão (informada manualmente): mantém o dia informado.
    [InlineData("2026-01-15", 1, 31, "2026-02-15")]
    [InlineData("2026-01-15", 1, 0, "2026-02-15")]
    public void AvancarVencimento_RestauraODiaDoCartao(string baseVencimento, int meses, int diaVencimento, string esperado)
    {
        FaturaCartaoCompetencia.AvancarVencimento(DateOnly.Parse(baseVencimento), meses, diaVencimento)
            .Should().Be(DateOnly.Parse(esperado));
    }

    [Theory]
    [InlineData("2026-12", 25, 5, "2027-01-01", "2027-01-31")]
    [InlineData("2026-02", 10, 20, "2026-02-01", "2026-02-28")]
    public void IntervaloDeVencimentos_CobreUmMesInteiro(string competencia, int fechamento, int vencimento, string inicio, string fim)
    {
        FaturaCartaoCompetencia.IntervaloDeVencimentos(competencia, fechamento, vencimento)
            .Should().Be((DateOnly.Parse(inicio), DateOnly.Parse(fim)));
    }
}
