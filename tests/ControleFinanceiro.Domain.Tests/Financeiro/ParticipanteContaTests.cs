using ControleFinanceiro.Domain.Financeiro;
using FluentAssertions;

namespace ControleFinanceiro.Domain.Tests.Financeiro;

public sealed class ParticipanteContaTests
{
    private static readonly Guid Ana = Guid.NewGuid();
    private static readonly Guid Bruno = Guid.NewGuid();
    private static readonly Guid Carla = Guid.NewGuid();

    [Fact]
    public void Definir_SemValores_DivideIgualmenteComCentavosNoPrimeiro()
    {
        var cotas = CotasParticipantes.Definir([Ana, Bruno, Carla], null, 100m, Ana);

        cotas.Select(c => c.Valor).Should().Equal(33.34m, 33.33m, 33.33m);
        cotas.Select(c => c.PessoaId).Should().Equal(Ana, Bruno, Carla);
    }

    [Fact]
    public void Definir_ComValoresQueFecham_UsaOsValores()
    {
        var cotas = CotasParticipantes.Definir([Ana, Bruno], [70m, 30m], 100m);

        cotas.Select(c => c.Valor).Should().Equal(70m, 30m);
    }

    [Fact]
    public void Definir_CreditoNegativo_AceitaCotasNegativas()
    {
        CotasParticipantes.Definir([Ana, Bruno], [-6m, -4m], -10m).Sum(c => c.Valor).Should().Be(-10m);
    }

    [Theory]
    [InlineData(new[] { 60.0, 30.0 }, "A soma das cotas")]
    [InlineData(new[] { 110.0, -10.0 }, "mesmo sinal")]
    [InlineData(new[] { 100.0, 0.0 }, "diferente de zero")]
    [InlineData(new[] { 50.005, 49.995 }, "duas casas")]
    [InlineData(new[] { 100.0 }, "um valor para cada")]
    public void Definir_ValoresInvalidos_Lanca(double[] valores, string mensagem)
    {
        var acao = () => CotasParticipantes.Definir([Ana, Bruno], valores.Select(v => (decimal)v).ToArray(), 100m);

        acao.Should().Throw<ArgumentException>().WithMessage($"*{mensagem}*");
    }

    [Fact]
    public void Definir_PessoasInvalidas_Lanca()
    {
        FluentActions.Invoking(() => CotasParticipantes.Definir([Ana], null, 100m))
            .Should().Throw<ArgumentException>().WithMessage("*duas pessoas*");
        FluentActions.Invoking(() => CotasParticipantes.Definir([Ana, Ana], null, 100m))
            .Should().Throw<ArgumentException>().WithMessage("*mais de uma vez*");
        FluentActions.Invoking(() => CotasParticipantes.Definir([Ana, Guid.Empty], null, 100m))
            .Should().Throw<ArgumentException>().WithMessage("*inválido*");
        FluentActions.Invoking(() => CotasParticipantes.Definir([Ana, Bruno], null, 100m, Carla))
            .Should().Throw<ArgumentException>().WithMessage("*principal*");
        FluentActions.Invoking(() => CotasParticipantes.Definir([Ana, Bruno], null, 0m))
            .Should().Throw<ArgumentException>().WithMessage("*zero*");
    }

    [Fact]
    public void Proporcionais_FechaAParteNoPrimeiro()
    {
        var referencia = new[] { new CotaParticipante(Ana, 50.01m), new CotaParticipante(Bruno, 50m) };

        var parcela = CotasParticipantes.Proporcionais(referencia, 100.01m, 33.35m);

        parcela.Sum(c => c.Valor).Should().Be(33.35m);
        parcela[1].Valor.Should().Be(16.67m);
    }

    [Fact]
    public void Proporcionais_SemValorDeReferencia_UsaPercentual()
    {
        var referencia = new[] { new CotaParticipante(Ana, 0m, 75m), new CotaParticipante(Bruno, 0m, 25m) };

        CotasParticipantes.Proporcionais(referencia, 0m, 200m).Select(c => c.Valor).Should().Equal(150m, 50m);
        CotasParticipantes.Proporcionais([], 0m, 200m).Should().BeEmpty();
    }

    [Fact]
    public void DividirIgualmente_QuantidadeInvalida_Lanca()
    {
        FluentActions.Invoking(() => CotasParticipantes.DividirIgualmente(10m, 0))
            .Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Criar_GravaValorEPercentual()
    {
        var contaId = Guid.NewGuid();
        var pagar = ParticipanteConta.CriarContaPagar(contaId, new CotaParticipante(Ana, 25m), 100m);
        var receber = ParticipanteConta.CriarContaReceber(contaId, new CotaParticipante(Bruno, 1m), 3m);

        pagar.ContaPagarId.Should().Be(contaId);
        pagar.ContaReceberId.Should().BeNull();
        pagar.TipoLancamento.Should().Be(TipoLancamentoRateio.ContaPagar);
        pagar.Percentual.Should().Be(25m);
        receber.ContaReceberId.Should().Be(contaId);
        receber.TipoLancamento.Should().Be(TipoLancamentoRateio.ContaReceber);
        receber.Percentual.Should().Be(33.3333m);
    }

    [Fact]
    public void AjustarValor_RecalculaPercentual_EContaZeradaMantemAnterior()
    {
        var participante = ParticipanteConta.CriarContaPagar(Guid.NewGuid(), new CotaParticipante(Ana, 25m), 100m);

        participante.AjustarValor(30m, 60m);
        participante.Valor.Should().Be(30m);
        participante.Percentual.Should().Be(50m);

        participante.AjustarValor(0m, 0m);
        participante.Percentual.Should().Be(50m);
    }

    [Fact]
    public void Criar_SemPessoa_Lanca()
    {
        FluentActions.Invoking(() => ParticipanteConta.CriarContaPagar(Guid.NewGuid(), new CotaParticipante(Guid.Empty, 1m), 1m))
            .Should().Throw<ArgumentException>();
    }
}
