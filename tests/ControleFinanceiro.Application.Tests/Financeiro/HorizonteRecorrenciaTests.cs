using ControleFinanceiro.Application.Financeiro.Recorrencias;
using FluentAssertions;
using Xunit;

namespace ControleFinanceiro.Application.Tests.Financeiro;

public sealed class HorizonteRecorrenciaTests
{
    private static readonly DateOnly Hoje = new(2026, 12, 14);

    [Fact]
    public void Limite_SemConfiguracao_SeisMesesAteOFimDoMes()
    {
        HorizonteRecorrencia.Limite(Hoje).Should().Be(new DateOnly(2027, 6, 30));
        HorizonteRecorrencia.LimiteGeracaoManual(Hoje).Should().Be(new DateOnly(2028, 12, 31));
    }

    [Theory]
    [InlineData(1, false, 2027, 1, 31)]
    [InlineData(14, false, 2028, 2, 29)]
    [InlineData(3, true, 2031, 12, 31)]
    public void Limite_ComConfiguracao(int meses, bool gerarTodas, int ano, int mes, int dia)
    {
        var configuracao = new ConfiguracaoHorizonteRecorrencia(meses, gerarTodas);

        HorizonteRecorrencia.Limite(Hoje, configuracao).Should().Be(new DateOnly(ano, mes, dia));
    }

    [Fact]
    public void GeracaoManual_TetoDe24Meses_OuDoModoGerarTodas()
    {
        new ConfiguracaoHorizonteRecorrencia(6, false).MesesMaximoGeracaoManual.Should().Be(24);
        new ConfiguracaoHorizonteRecorrencia(24, false).MesesMaximoGeracaoManual.Should().Be(24);
        new ConfiguracaoHorizonteRecorrencia(6, true).MesesMaximoGeracaoManual.Should().Be(60);

        var acao = () => HorizonteRecorrencia.ValidarGeracaoManual(new DateOnly(2029, 1, 1), Hoje);
        acao.Should().Throw<ControleFinanceiro.Application.Common.Exceptions.ApplicationValidationException>();
        HorizonteRecorrencia.ValidarGeracaoManual(
            new DateOnly(2029, 1, 1), Hoje, new ConfiguracaoHorizonteRecorrencia(6, true));
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    [InlineData(24, true)]
    [InlineData(25, false)]
    public void Validator_AceitaDe1A24(int meses, bool valido)
    {
        var resultado = new AtualizarConfiguracaoRecorrenciaValidator()
            .Validate(new ControleFinanceiro.Contracts.Financeiro.Common.AtualizarConfiguracaoRecorrenciaRequest(meses, false));

        resultado.IsValid.Should().Be(valido);
    }
}
