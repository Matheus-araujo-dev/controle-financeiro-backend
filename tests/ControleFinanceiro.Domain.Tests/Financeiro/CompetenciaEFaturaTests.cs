using ControleFinanceiro.Domain.Financeiro;
using FluentAssertions;

namespace ControleFinanceiro.Domain.Tests.Financeiro;

/// <summary>ARQ-12: value object Competencia e reabertura de pagamento de fatura.</summary>
public sealed class CompetenciaEFaturaTests
{
    [Fact]
    public void Competencia_ParseEProxima()
    {
        var competencia = Competencia.Parse("2026-12");

        competencia.Ano.Should().Be(2026);
        competencia.Mes.Should().Be(12);
        competencia.Proxima().ToString().Should().Be("2027-01");
        competencia.UltimoDia.Should().Be(new DateOnly(2026, 12, 31));
    }

    [Theory]
    [InlineData("2026-13")]
    [InlineData("26-01")]
    [InlineData("")]
    [InlineData(null)]
    public void Competencia_Invalida_NaoEhAceita(string? valor)
    {
        Competencia.TryParse(valor, out _).Should().BeFalse();
    }

    [Fact]
    public void FaturaCartao_CompetenciaInvalida_EhRecusada()
    {
        var act = () => FaturaCartao.Criar(Guid.NewGuid(), "2026-13", new DateOnly(2026, 4, 10), new DateOnly(2026, 4, 20), 0m, null);

        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void ReabrirPagamento_DepoisDoFechamento_VoltaParaFechada()
    {
        var fatura = FaturaCartao.Criar(Guid.NewGuid(), "2026-04", new DateOnly(2026, 4, 10), new DateOnly(2026, 4, 20), 100m, null);
        fatura.Pagar(new DateOnly(2026, 4, 15), Guid.NewGuid(), null);

        fatura.ReabrirPagamento(hoje: new DateOnly(2026, 4, 16));

        fatura.Status.Should().Be(StatusFaturaCartao.Fechada);
        fatura.AtualizarDadosGerados(new DateOnly(2026, 4, 12), new DateOnly(2026, 4, 22), [150m]).Should().BeFalse();
        fatura.DataVencimento.Should().Be(new DateOnly(2026, 4, 20), "fatura fechada não é re-datada");
        fatura.ValorTotal.Should().Be(150m);
    }

    [Fact]
    public void ReabrirPagamento_AntesDoFechamento_VoltaParaAberta()
    {
        var fatura = FaturaCartao.Criar(Guid.NewGuid(), "2026-04", new DateOnly(2026, 4, 10), new DateOnly(2026, 4, 20), 100m, null);
        fatura.Pagar(new DateOnly(2026, 4, 5), Guid.NewGuid(), null);

        fatura.ReabrirPagamento(hoje: new DateOnly(2026, 4, 6));

        fatura.Status.Should().Be(StatusFaturaCartao.Aberta);
    }
}
