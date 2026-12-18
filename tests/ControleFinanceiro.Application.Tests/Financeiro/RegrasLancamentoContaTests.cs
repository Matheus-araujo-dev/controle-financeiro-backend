using ControleFinanceiro.Application.Common.Exceptions;
using ControleFinanceiro.Application.Financeiro.Common;
using FluentAssertions;

namespace ControleFinanceiro.Application.Tests.Financeiro;

public sealed class RegrasLancamentoContaTests
{
    private static readonly DateOnly Hoje = new(2026, 12, 18);

    private static Action Garantir(
        string? documento = null, string? descricao = "Conta", string? observacao = null,
        decimal desconto = 0, decimal juros = 0, decimal multa = 0, int parcelas = 1, DateOnly? liquidacao = null, bool receber = false) =>
        () => RegrasLancamentoConta.Garantir(documento, descricao, observacao, desconto, juros, multa, parcelas, liquidacao, Hoje, receber);

    [Fact]
    public void NosLimites_EComVencimentoOuLiquidacaoHoje_Aceita()
    {
        Garantir(new string('d', 80), new string('a', 200), new string('o', 1000), liquidacao: Hoje).Should().NotThrow();
        Garantir(parcelas: 120).Should().NotThrow();
    }

    [Theory]
    [InlineData("NumeroDocumento")]
    [InlineData("Descricao")]
    [InlineData("Observacao")]
    [InlineData("ValorDesconto")]
    [InlineData("ValorJuros")]
    [InlineData("ValorMulta")]
    [InlineData("QuantidadeParcelas")]
    [InlineData("DataLiquidacao")]
    public void ForaDoLimite_Recusa400ComOCampo(string campo)
    {
        var acao = campo switch
        {
            "NumeroDocumento" => Garantir(documento: new string('d', 81)),
            "Descricao" => Garantir(descricao: new string('a', 201)),
            "Observacao" => Garantir(observacao: new string('o', 1001)),
            "ValorDesconto" => Garantir(desconto: -1),
            "ValorJuros" => Garantir(juros: -1),
            "ValorMulta" => Garantir(multa: -1),
            "QuantidadeParcelas" => Garantir(parcelas: 121),
            _ => Garantir(liquidacao: Hoje.AddDays(1))
        };

        acao.Should().Throw<ApplicationValidationException>().Which.Errors.Should().ContainKey(campo);
    }

    [Fact]
    public void DataFutura_MensagemPorTipo()
    {
        Garantir(liquidacao: Hoje.AddDays(1)).Should().Throw<ApplicationValidationException>()
            .WithMessage(RegrasLancamentoConta.MensagemPagamentoFuturo);
        Garantir(liquidacao: Hoje.AddDays(1), receber: true).Should().Throw<ApplicationValidationException>()
            .WithMessage(RegrasLancamentoConta.MensagemRecebimentoFuturo);
    }

    [Fact]
    public void Parcelado_DescricaoPrecisaCaberComONumeroDaParcela()
    {
        Garantir(descricao: new string('a', 200), parcelas: 12).Should().Throw<ApplicationValidationException>()
            .Which.Errors["Descricao"].Single().Should().Contain("194");
        Garantir(descricao: new string('a', 194), parcelas: 12).Should().NotThrow();
    }
}
