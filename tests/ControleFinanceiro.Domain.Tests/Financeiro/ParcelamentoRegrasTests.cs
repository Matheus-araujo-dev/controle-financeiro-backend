using ControleFinanceiro.Domain.Financeiro;
using FluentAssertions;

namespace ControleFinanceiro.Domain.Tests.Financeiro;

/// <summary>
/// Regras de parcelamento: fechamento exato dos centavos com desconto/juros/multa e
/// vencimentos em fim de mês (o dia some em mês curto, mas volta nos meses seguintes).
/// </summary>
public sealed class ParcelamentoRegrasTests
{
    [Theory]
    [InlineData(1200, 50, 0, 0, 12)]
    [InlineData(1000, 0, 10.01, 0, 7)]
    [InlineData(999.99, 13.37, 4.56, 2.01, 9)]
    [InlineData(100, 0.01, 0, 0, 3)]
    public void ContaPagar_CriarParcelas_ComDescontoJurosOuMulta_DeveFecharExatamenteNoTotal(
        decimal original, decimal desconto, decimal juros, decimal multa, int quantidade)
    {
        var total = original - desconto + juros + multa;

        var parcelas = ContaPagar.CriarParcelas(
            null, new DateOnly(2026, 4, 4), null, Guid.NewGuid(), new DateOnly(2026, 4, 10), Guid.NewGuid(),
            null, null, original, desconto, juros, multa, quantidade, null, "Compra", null,
            StatusConta.PendenteId, false, null, OrigemLancamento.Manual,
            [RateioPlano.Create(Guid.NewGuid(), total)]);

        parcelas.Should().HaveCount(quantidade);
        parcelas.Sum(x => x.ValorLiquido).Should().Be(total);
        parcelas.Sum(x => x.ValorOriginal).Should().Be(original);
        parcelas.Sum(x => x.ValorDesconto).Should().Be(desconto);
        parcelas.Sum(x => x.ValorJuros).Should().Be(juros);
        parcelas.Sum(x => x.ValorMulta).Should().Be(multa);
        parcelas.Should().OnlyContain(x => x.ValorLiquido == x.ValorOriginal - x.ValorDesconto + x.ValorJuros + x.ValorMulta);
        parcelas.Should().OnlyContain(x => x.Rateios.Sum(r => r.Valor) == x.ValorLiquido);
    }

    [Theory]
    [InlineData(1200, 50, 0, 0, 12)]
    [InlineData(1000, 0, 10.01, 0, 7)]
    public void ContaPagar_CriarParcelasCartao_ComDescontoOuJuros_DeveFecharExatamenteNoTotal(
        decimal original, decimal desconto, decimal juros, decimal multa, int quantidade)
    {
        var total = original - desconto + juros + multa;

        var parcelas = CriarParcelasCartao(
            new DateOnly(2026, 4, 8), quantidade, diaFechamento: 5, diaVencimento: 15,
            original: original, desconto: desconto, juros: juros, multa: multa);

        parcelas.Should().HaveCount(quantidade);
        parcelas.Sum(x => x.ValorLiquido).Should().Be(total);
        parcelas.Should().OnlyContain(x => x.Rateios.Sum(r => r.Valor) == x.ValorLiquido);
    }

    [Theory]
    [InlineData(1200, 50, 0, 0, 12)]
    [InlineData(1000, 0, 10.01, 0, 7)]
    [InlineData(999.99, 13.37, 4.56, 2.01, 9)]
    public void ContaReceber_CriarParcelas_ComDescontoJurosOuMulta_DeveFecharExatamenteNoTotal(
        decimal original, decimal desconto, decimal juros, decimal multa, int quantidade)
    {
        var total = original - desconto + juros + multa;

        var parcelas = ContaReceber.CriarParcelas(
            null, new DateOnly(2026, 1, 1), null, Guid.NewGuid(), new DateOnly(2026, 1, 10), Guid.NewGuid(),
            null, null, original, desconto, juros, multa, quantidade, "Venda", null, StatusConta.PendenteId,
            false, null, OrigemLancamento.Manual, [RateioPlano.Create(Guid.NewGuid(), total)]);

        parcelas.Should().HaveCount(quantidade);
        parcelas.Sum(x => x.ValorLiquido).Should().Be(total);
        parcelas.Should().OnlyContain(x => x.ValorLiquido == x.ValorOriginal - x.ValorDesconto + x.ValorJuros + x.ValorMulta);
        parcelas.Should().OnlyContain(x => x.Rateios.Sum(r => r.Valor) == x.ValorLiquido);
    }

    [Fact]
    public void ContaPagar_CriarParcelas_ComVencimentoNoDia31_DeveCairNoUltimoDiaSemArrastar()
    {
        var parcelas = ContaPagar.CriarParcelas(
            null, new DateOnly(2026, 1, 31), null, Guid.NewGuid(), new DateOnly(2026, 1, 31), Guid.NewGuid(),
            null, null, 400m, 0, 0, 0, 4, null, "Compra", null,
            StatusConta.PendenteId, false, null, OrigemLancamento.Manual,
            [RateioPlano.Create(Guid.NewGuid(), 400m)]);

        parcelas.Select(x => x.DataVencimento).Should().Equal(
            new DateOnly(2026, 1, 31), new DateOnly(2026, 2, 28), new DateOnly(2026, 3, 31), new DateOnly(2026, 4, 30));
    }

    [Fact]
    public void ContaPagar_CriarParcelasCartao_CompraNoFimDoMesComFechamentoDia29_NaoDeveRepetirNemPularFatura()
    {
        var parcelas = CriarParcelasCartao(new DateOnly(2026, 1, 30), 3, diaFechamento: 29, diaVencimento: 10);

        parcelas.Select(x => x.DataVencimento).Should().Equal(
            new DateOnly(2026, 3, 10), new DateOnly(2026, 4, 10), new DateOnly(2026, 5, 10));
    }

    [Fact]
    public void ContaPagar_CriarParcelasCartao_ComVencimentoDia31EmMesCurto_DeveVoltarAoDia31NosMesesSeguintes()
    {
        var parcelas = CriarParcelasCartao(
            new DateOnly(2026, 1, 25), 4, diaFechamento: 20, diaVencimento: 31,
            vencimentoOverride: new DateOnly(2026, 2, 28));

        parcelas.Select(x => x.DataVencimento).Should().Equal(
            new DateOnly(2026, 2, 28), new DateOnly(2026, 3, 31), new DateOnly(2026, 4, 30), new DateOnly(2026, 5, 31));
    }

    [Fact]
    public void ContaPagar_CriarParcelasCartao_ComVencimentoForaDoDiaDoCartao_DeveManterODiaInformado()
    {
        var parcelas = CriarParcelasCartao(
            new DateOnly(2026, 2, 25), 3, diaFechamento: 20, diaVencimento: 10,
            vencimentoOverride: new DateOnly(2026, 3, 12));

        parcelas.Select(x => x.DataVencimento).Should().Equal(
            new DateOnly(2026, 3, 12), new DateOnly(2026, 4, 12), new DateOnly(2026, 5, 12));
    }

    [Fact]
    public void ContaPagar_CriarParcelasCartaoImportadas_ComVencimentoDia30EmFevereiro_DeveVoltarAoDia30()
    {
        var parcelas = ContaPagar.CriarParcelasCartaoImportadas(
            new DateOnly(2026, 1, 15), null, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 100m,
            numeroParcelaAtual: 2, quantidadeParcelas: 4, "Loja 2/4", null, false, null,
            [RateioPlano.Create(Guid.NewGuid(), 100m)],
            dataVencimentoParcelaAtual: new DateOnly(2026, 2, 28),
            dataCompra: new DateOnly(2026, 1, 15),
            diaVencimentoFatura: 30);

        parcelas.Select(x => x.DataVencimento).Should().Equal(
            new DateOnly(2026, 2, 28), new DateOnly(2026, 3, 30), new DateOnly(2026, 4, 30));
    }

    [Theory]
    [InlineData("2026-02-28", 1, 31, "2026-03-31")]
    [InlineData("2026-02-28", 2, 31, "2026-04-30")]
    [InlineData("2026-02-28", 1, 28, "2026-03-28")]
    [InlineData("2026-03-12", 1, 10, "2026-04-12")]
    [InlineData("2026-01-31", 1, 31, "2026-02-28")]
    [InlineData("2026-04-30", 0, 31, "2026-04-30")]
    public void FaturaCartaoCompetencia_AvancarVencimento_DeveRespeitarODiaDoCartao(
        string vencimentoBase, int meses, int diaVencimento, string esperado)
    {
        FaturaCartaoCompetencia.AvancarVencimento(DateOnly.Parse(vencimentoBase), meses, diaVencimento)
            .Should().Be(DateOnly.Parse(esperado));
    }

    [Theory]
    [InlineData("2026-01-30", 29, 10, 0, "2026-02", "2026-03-10")]
    [InlineData("2026-01-30", 29, 10, 1, "2026-03", "2026-04-10")]
    [InlineData("2026-01-30", 29, 10, 2, "2026-04", "2026-05-10")]
    [InlineData("2026-04-08", 5, 15, 1, "2026-06", "2026-06-15")]
    public void FaturaCartaoCompetencia_CalcularParcela_DeveSomarMesesNaCompetenciaDaPrimeiraParcela(
        string dataCompra, int diaFechamento, int diaVencimento, int indice, string competencia, string vencimento)
    {
        var resultado = FaturaCartaoCompetencia.CalcularParcela(DateOnly.Parse(dataCompra), diaFechamento, diaVencimento, indice);

        resultado.Competencia.Should().Be(competencia);
        resultado.DataVencimento.Should().Be(DateOnly.Parse(vencimento));
    }

    private static IReadOnlyCollection<ContaPagar> CriarParcelasCartao(
        DateOnly dataCompra, int quantidade, int diaFechamento, int diaVencimento,
        decimal original = 300m, decimal desconto = 0m, decimal juros = 0m, decimal multa = 0m,
        DateOnly? vencimentoOverride = null)
    {
        var total = original - desconto + juros + multa;
        return ContaPagar.CriarParcelasCartao(
            null, dataCompra, null, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            original, desconto, juros, multa, quantidade, null, "Compra", null,
            StatusConta.EmFaturaId, false, null, OrigemLancamento.Manual,
            [RateioPlano.Create(Guid.NewGuid(), total)],
            diaFechamento, diaVencimento, dataCompra, vencimentoOverride);
    }
}
