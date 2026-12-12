using ControleFinanceiro.Domain.Financeiro;
using FluentAssertions;

namespace ControleFinanceiro.Domain.Tests.Financeiro;

/// <summary>ARQ-03/CC-02/ARQ-11: máquina de estados de ContaPagar/ContaReceber protegida pelo agregado.</summary>
public sealed class ContaFinanceiraEstadosTests
{
    private static ContaPagar ContaPagarPendente(Guid? cartaoId = null, Guid? contaBancariaId = null) =>
        ContaPagar.Criar(null, new DateOnly(2026, 4, 4), null, Guid.NewGuid(), new DateOnly(2026, 4, 10),
            Guid.NewGuid(), cartaoId, contaBancariaId, 100m, 0m, 0m, 0m, 1, 1, null, null, "Conta", null,
            StatusConta.PendenteId, false, null, OrigemLancamento.Manual, [RateioPlano.Create(Guid.NewGuid(), 100m)]);

    private static ContaReceber ContaReceberPendente(Guid? contaBancariaId = null) =>
        ContaReceber.Criar(null, new DateOnly(2026, 4, 4), null, Guid.NewGuid(), new DateOnly(2026, 4, 10),
            Guid.NewGuid(), null, contaBancariaId, 100m, 0m, 0m, 0m, 1, 1, null, "Recebimento", null,
            StatusConta.PendenteId, false, null, OrigemLancamento.Manual, [RateioPlano.Create(Guid.NewGuid(), 100m)]);

    [Fact]
    public void ContaPagar_LiquidarDuasVezes_EhRecusado()
    {
        var conta = ContaPagarPendente();
        conta.Liquidar(new DateOnly(2026, 4, 10), Guid.NewGuid());

        var act = () => conta.Liquidar(new DateOnly(2026, 4, 11), Guid.NewGuid());

        act.Should().Throw<InvalidOperationException>().WithMessage("*já está liquidada*");
    }

    [Fact]
    public void ContaReceber_LiquidarDuasVezes_EhRecusado()
    {
        var conta = ContaReceberPendente();
        conta.Liquidar(new DateOnly(2026, 4, 10), Guid.NewGuid());

        var act = () => conta.Liquidar(new DateOnly(2026, 4, 11), Guid.NewGuid());

        act.Should().Throw<InvalidOperationException>().WithMessage("*já está liquidada*");
    }

    [Fact]
    public void PagamentoParcial_FicaParcialEDepoisPodeSerQuitado()
    {
        var conta = ContaPagarPendente();
        var banco = Guid.NewGuid();

        conta.RegistrarPagamentoParcial(new DateOnly(2026, 4, 10), banco);
        conta.StatusContaId.Should().Be(StatusConta.ParcialId);

        conta.Liquidar(new DateOnly(2026, 4, 20), banco);
        conta.StatusContaId.Should().Be(StatusConta.LiquidadaId);
    }

    [Fact]
    public void Cancelar_ContaParcial_EhRecusado()
    {
        var pagar = ContaPagarPendente();
        pagar.RegistrarPagamentoParcial(new DateOnly(2026, 4, 10), Guid.NewGuid());
        var receber = ContaReceberPendente();
        receber.RegistrarPagamentoParcial(new DateOnly(2026, 4, 10), Guid.NewGuid());

        pagar.Invoking(c => c.Cancelar()).Should().Throw<InvalidOperationException>().WithMessage("*parcial*");
        receber.Invoking(c => c.Cancelar()).Should().Throw<InvalidOperationException>().WithMessage("*parcial*");
    }

    [Fact]
    public void Cancelar_DuasVezes_EhIdempotente()
    {
        var conta = ContaPagarPendente();
        conta.Cancelar();

        conta.Invoking(c => c.Cancelar()).Should().NotThrow();
        conta.StatusContaId.Should().Be(StatusConta.CanceladaId);
    }

    [Fact]
    public void Estornar_PreservaAContaBancariaPrevista()
    {
        var prevista = Guid.NewGuid();
        var conta = ContaPagarPendente(contaBancariaId: prevista);
        conta.Liquidar(new DateOnly(2026, 4, 10), prevista);

        conta.Estornar();

        conta.StatusContaId.Should().Be(StatusConta.PendenteId);
        conta.ContaBancariaId.Should().Be(prevista);
        conta.DataLiquidacao.Should().BeNull();
    }

    [Fact]
    public void Estornar_CompraDeCartao_VoltaParaEmFatura()
    {
        var conta = ContaPagarPendente(cartaoId: Guid.NewGuid());
        conta.Liquidar(new DateOnly(2026, 4, 10), Guid.NewGuid());

        conta.Estornar();

        conta.StatusContaId.Should().Be(StatusConta.EmFaturaId);
    }

    [Fact]
    public void Atualizar_PreservaOStatusAtual()
    {
        var conta = ContaPagarPendente();
        conta.RegistrarPagamentoParcial(new DateOnly(2026, 4, 10), Guid.NewGuid());

        conta.Atualizar(null, conta.DataEmissao, null, conta.RecebedorId, conta.DataVencimento, conta.FormaPagamentoId,
            null, conta.ContaBancariaId, 100m, 0m, 0m, 0m, "Conta editada", null,
            [RateioPlano.Create(conta.Rateios.Single().ContaGerencialId, 100m)]);

        conta.StatusContaId.Should().Be(StatusConta.ParcialId);
        conta.Descricao.Should().Be("Conta editada");
    }

    [Fact]
    public void Atualizar_RemoverCartao_VoltaDeEmFaturaParaPendente()
    {
        var conta = ContaPagarPendente(cartaoId: Guid.NewGuid());
        conta.StatusContaId.Should().Be(StatusConta.EmFaturaId);

        conta.Atualizar(null, conta.DataEmissao, null, conta.RecebedorId, conta.DataVencimento, conta.FormaPagamentoId,
            null, null, 100m, 0m, 0m, 0m, "Sem cartão", null,
            [RateioPlano.Create(conta.Rateios.Single().ContaGerencialId, 100m)]);

        conta.StatusContaId.Should().Be(StatusConta.PendenteId);
    }

    [Fact]
    public void ContaReceber_Atualizar_PreservaFuturo()
    {
        var conta = ContaReceber.Criar(null, new DateOnly(2026, 4, 4), null, Guid.NewGuid(), new DateOnly(2026, 6, 10),
            Guid.NewGuid(), null, null, 100m, 0m, 0m, 0m, 1, 1, null, "Futuro", null,
            StatusConta.FuturoId, false, null, OrigemLancamento.Manual, [RateioPlano.Create(Guid.NewGuid(), 100m)]);

        conta.Atualizar(null, conta.DataEmissao, null, conta.PagadorId, conta.DataVencimento, conta.FormaPagamentoId,
            null, null, 120m, 0m, 0m, 0m, "Futuro", null,
            [RateioPlano.Create(conta.Rateios.Single().ContaGerencialId, 120m)]);

        conta.StatusContaId.Should().Be(StatusConta.FuturoId);
    }

    [Fact]
    public void CriarParcelas_ContaUnicaEmMesFuturo_NasceFuturo()
    {
        var contas = ContaPagar.CriarParcelas(null, new DateOnly(2026, 4, 4), null, Guid.NewGuid(), new DateOnly(2026, 6, 10),
            Guid.NewGuid(), null, null, 100m, 0m, 0m, 0m, 1, null, "Única", null, StatusConta.PendenteId, false, null,
            OrigemLancamento.Manual, [RateioPlano.Create(Guid.NewGuid(), 100m)], new DateOnly(2026, 4, 4));

        contas.Single().StatusContaId.Should().Be(StatusConta.FuturoId);
    }

    [Fact]
    public void ContaReceber_CriarParcelas_ContaUnicaEmMesFuturo_NasceFuturo()
    {
        var contas = ContaReceber.CriarParcelas(null, new DateOnly(2026, 4, 4), null, Guid.NewGuid(), new DateOnly(2026, 6, 10),
            Guid.NewGuid(), null, null, 100m, 0m, 0m, 0m, 1, "Única", null, StatusConta.PendenteId, false, null,
            OrigemLancamento.Manual, [RateioPlano.Create(Guid.NewGuid(), 100m)], new DateOnly(2026, 4, 4));

        contas.Single().StatusContaId.Should().Be(StatusConta.FuturoId);
    }

    [Fact]
    public void CriarParcelas_DescricaoComDataNoFim_NaoPerdeAData()
    {
        var parcelas = ContaPagar.CriarParcelas(null, new DateOnly(2026, 4, 4), null, Guid.NewGuid(), new DateOnly(2026, 4, 10),
            Guid.NewGuid(), null, null, 300m, 0m, 0m, 0m, 3, null, "Ingresso show 10/12", null, StatusConta.PendenteId, false, null,
            OrigemLancamento.Manual, [RateioPlano.Create(Guid.NewGuid(), 300m)]).ToList();

        parcelas.Select(p => p.Descricao).Should().Equal(
            "Ingresso show 10/12 1/3", "Ingresso show 10/12 2/3", "Ingresso show 10/12 3/3");
    }

    [Fact]
    public void CriarParaFatura_EhIdentificadaComoPagamentoDeFatura()
    {
        var conta = ContaPagar.CriarParaFatura(Guid.NewGuid(), new DateOnly(2026, 9, 20), Guid.NewGuid(), 100m, "Fatura", new DateOnly(2026, 9, 1));
        conta.EhPagamentoDeFatura.Should().BeFalse("ainda não está vinculada a uma fatura");

        conta.VincularFaturaCartao(Guid.NewGuid());

        conta.EhPagamentoDeFatura.Should().BeTrue();
        conta.Rateios.Should().BeEmpty();
    }
}
