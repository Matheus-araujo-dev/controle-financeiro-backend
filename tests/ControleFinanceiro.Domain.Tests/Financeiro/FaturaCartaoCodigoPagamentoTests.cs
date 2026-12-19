using ControleFinanceiro.Domain.Financeiro;
using FluentAssertions;

namespace ControleFinanceiro.Domain.Tests.Financeiro;

public sealed class FaturaCartaoCodigoPagamentoTests
{
    private const string Boleto = "00190500954014481606906809350314337370000000100";

    private static FaturaCartao Nova() =>
        FaturaCartao.Criar(Guid.NewGuid(), "2026-05", new DateOnly(2026, 4, 28), new DateOnly(2026, 5, 5), 300m, null);

    [Fact]
    public void FaturaAberta_NaoAceitaCodigo()
    {
        var fatura = Nova();
        var acao = () => fatura.DefinirCodigoPagamento(CodigoPagamento.Analisar(Boleto));
        acao.Should().Throw<InvalidOperationException>();
        fatura.CodigoPagamento.Should().BeNull();
    }

    [Fact]
    public void FaturaFechada_DefineERemoveSemMudarValorNemStatus()
    {
        var fatura = Nova();
        fatura.Fechar();
        fatura.DefinirCodigoPagamento(CodigoPagamento.Analisar(Boleto));
        fatura.CodigoPagamento.Should().Be(Boleto);
        fatura.TipoCodigoPagamento.Should().Be(TipoCodigoPagamento.BoletoBancario);
        fatura.ValorTotal.Should().Be(300m);
        fatura.Status.Should().Be(StatusFaturaCartao.Fechada);

        fatura.DefinirCodigoPagamento(null);
        fatura.CodigoPagamento.Should().BeNull();
        fatura.TipoCodigoPagamento.Should().BeNull();
        fatura.ValorTotal.Should().Be(300m);
    }
}
