using ControleFinanceiro.Application.Cadastros.Pessoas;
using FluentAssertions;
using Xunit;

namespace ControleFinanceiro.Application.Tests.Cadastros;

/// <summary>Sugestão de promover avulsa: 3 contas em 90 dias; dispensada só volta com 90 dias E 3 contas a mais.</summary>
public sealed class SugestaoPromocaoAvulsaTests
{
    private static readonly DateTime Agora = new(2026, 12, 15, 12, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData(2, false)]
    [InlineData(3, true)]
    [InlineData(5, true)]
    public void SemDispensa_SugereComTresContasEm90Dias(int recentes, bool esperado) =>
        PessoaAvulsaAppService.DeveSugerirPromocao(recentes, 10, null, null, Agora).Should().Be(esperado);

    [Fact]
    public void Dispensada_Ha90DiasMasSemTresContasNovas_NaoSugere() =>
        PessoaAvulsaAppService.DeveSugerirPromocao(5, 5, Agora.AddDays(-120), 3, Agora).Should().BeFalse();

    [Fact]
    public void Dispensada_ComTresContasNovasMasMenosDe90Dias_NaoSugere() =>
        PessoaAvulsaAppService.DeveSugerirPromocao(6, 6, Agora.AddDays(-30), 3, Agora).Should().BeFalse();

    [Fact]
    public void Dispensada_ComTresContasNovasE90Dias_VoltaASugerir()
    {
        PessoaAvulsaAppService.DeveSugerirPromocao(0, 6, Agora.AddDays(-90), 3, Agora).Should().BeTrue();
        PessoaAvulsaAppService.DeveSugerirPromocao(0, 5, Agora.AddDays(-90), 3, Agora).Should().BeFalse();
    }

    [Fact]
    public void ContagemVinculos_DescreveSoOQueExiste()
    {
        new ContagemVinculosPessoa(2, 0, 0, 1, 0, 0, 0, 0, 0, 0, 1, 0).Descrever()
            .Should().Be("2 conta(s) a pagar, 1 recorrência(s), 1 memória(s) de estabelecimento");
        new ContagemVinculosPessoa(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0).Descrever().Should().Be("nenhum vínculo");
        new ContagemVinculosPessoa(1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1).Total.Should().Be(12);
    }
}
