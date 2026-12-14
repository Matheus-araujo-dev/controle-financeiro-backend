using ControleFinanceiro.Domain.Identidade;
using FluentAssertions;
using Xunit;

namespace ControleFinanceiro.Domain.Tests.Identidade;

public sealed class FamiliaHorizonteRecorrenciaTests
{
    [Fact]
    public void FamiliaNova_UsaOPadraoDeSeisMeses()
    {
        var familia = Familia.Criar("Casa");

        familia.HorizonteRecorrenciaMeses.Should().Be(6);
        familia.GerarTodasOcorrenciasRecorrencia.Should().BeFalse();
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(24, false)]
    [InlineData(12, true)]
    public void ConfigurarHorizonteRecorrencia_DentroDoIntervalo_Grava(int meses, bool gerarTodas)
    {
        var familia = Familia.Criar("Casa");

        familia.ConfigurarHorizonteRecorrencia(meses, gerarTodas);

        familia.HorizonteRecorrenciaMeses.Should().Be(meses);
        familia.GerarTodasOcorrenciasRecorrencia.Should().Be(gerarTodas);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(25)]
    public void ConfigurarHorizonteRecorrencia_ForaDoIntervalo_Recusa(int meses)
    {
        var familia = Familia.Criar("Casa");

        var acao = () => familia.ConfigurarHorizonteRecorrencia(meses, false);

        acao.Should().Throw<ArgumentOutOfRangeException>();
        familia.HorizonteRecorrenciaMeses.Should().Be(6);
    }
}
