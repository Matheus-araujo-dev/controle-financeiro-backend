using ControleFinanceiro.Domain.Financeiro;
using ControleFinanceiro.Domain.Tests.Builders;
using FluentAssertions;

namespace ControleFinanceiro.Domain.Tests.Financeiro;

/// <summary>TST-06: operações de <see cref="ContaPagar"/> que não tinham teste de domínio.</summary>
public sealed class ContaPagarOperacoesTests
{
    [Fact]
    public void Cancelar_Pendente_FicaCanceladaECancelarDeNovoNaoMudaNada()
    {
        var conta = new ContaPagarBuilder().Pendente().Build();

        conta.Cancelar();
        conta.Cancelar();

        conta.StatusContaId.Should().Be(StatusConta.CanceladaId);
    }

    [Theory]
    [MemberData(nameof(StatusQueNaoCancelam))]
    public void Cancelar_LiquidadaOuParcial_EhRecusado(Guid status)
    {
        var conta = new ContaPagarBuilder().ComStatusContaId(status).Build();

        conta.Invoking(c => c.Cancelar()).Should().Throw<InvalidOperationException>();
        conta.StatusContaId.Should().Be(status);
    }

    public static TheoryData<Guid> StatusQueNaoCancelam => [StatusConta.LiquidadaId, StatusConta.ParcialId];

    [Fact]
    public void Liquidar_Cancelada_EhRecusado()
    {
        var conta = new ContaPagarBuilder().Cancelada().Build();

        conta.Invoking(c => c.Liquidar(new DateOnly(2026, 4, 10), Guid.NewGuid()))
            .Should().Throw<InvalidOperationException>().WithMessage("*cancelada*");
    }

    [Fact]
    public void RegistrarPagamentoParcial_FicaParcialELiquidarDepoisQuita()
    {
        var conta = new ContaPagarBuilder().Pendente().Build();
        var banco = Guid.NewGuid();

        conta.RegistrarPagamentoParcial(new DateOnly(2026, 4, 5), banco);
        conta.StatusContaId.Should().Be(StatusConta.ParcialId);
        conta.DataLiquidacao.Should().Be(new DateOnly(2026, 4, 5));

        conta.Liquidar(new DateOnly(2026, 4, 9), banco);
        conta.StatusContaId.Should().Be(StatusConta.LiquidadaId);
        conta.DataLiquidacao.Should().Be(new DateOnly(2026, 4, 9));
    }

    [Fact]
    public void Estornar_CompraDeCartaoLiquidada_VoltaParaEmFatura()
    {
        var conta = new ContaPagarBuilder().ComCartaoId(Guid.NewGuid()).Liquidada().Build();

        conta.Estornar();

        conta.StatusContaId.Should().Be(StatusConta.EmFaturaId);
        conta.DataLiquidacao.Should().BeNull();
    }

    [Fact]
    public void AtualizarValorLiquido_RecalculaOriginalPreservandoDescontoJurosEMulta()
    {
        var conta = new ContaPagarBuilder()
            .ComValorOriginal(100m).ComValorDesconto(10m).ComValorJuros(5m).ComValorMulta(2m)
            .Build();
        conta.ValorLiquido.Should().Be(97m);
        var categoria = Guid.NewGuid();

        conta.AtualizarValorLiquido(120.005m, [RateioPlano.Create(categoria, 120.01m)]);

        conta.ValorLiquido.Should().Be(120.01m, "arredonda para centavos, metade para cima");
        conta.ValorOriginal.Should().Be(123.01m, "original = líquido + desconto - juros - multa");
        conta.Rateios.Should().ContainSingle(r => r.ContaGerencialId == categoria && r.Valor == 120.01m);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public void AtualizarValorLiquido_NaoPositivo_EhRecusado(decimal valor)
    {
        var conta = new ContaPagarBuilder().Build();

        conta.Invoking(c => c.AtualizarValorLiquido(valor, [RateioPlano.Create(Guid.NewGuid(), 1m)]))
            .Should().Throw<ArgumentException>();
        conta.ValorLiquido.Should().Be(100m);
    }

    [Fact]
    public void AtualizarValorLiquido_QueDeixariaOriginalNaoPositivo_EhRecusadoSemMudarAConta()
    {
        // Juros de 200 sobre original 100: líquido 300. Baixar o líquido para 50 exigiria original -150.
        var conta = new ContaPagarBuilder().ComValorOriginal(100m).ComValorJuros(200m).Build();

        conta.Invoking(c => c.AtualizarValorLiquido(50m, [RateioPlano.Create(Guid.NewGuid(), 50m)]))
            .Should().Throw<ArgumentException>().WithMessage("*original*");
        conta.ValorLiquido.Should().Be(300m);
        conta.ValorOriginal.Should().Be(100m);
    }

    [Fact]
    public void AtualizarValorLiquido_ContaLiquidada_EhRecusado()
    {
        var conta = new ContaPagarBuilder().Liquidada().Build();

        conta.Invoking(c => c.AtualizarValorLiquido(50m, [RateioPlano.Create(Guid.NewGuid(), 50m)]))
            .Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void PausaDeRecorrencia_CancelaSoOcorrenciaFuturaEARetomadaRestaura()
    {
        var futura = new ContaPagarBuilder().ComStatusContaId(StatusConta.FuturoId).Build();
        var pendente = new ContaPagarBuilder().Pendente().Build();
        var cartao = new ContaPagarBuilder().ComCartaoId(Guid.NewGuid()).ComStatusContaId(StatusConta.EmFaturaId).Build();

        futura.CancelarPorPausaRecorrencia();
        pendente.CancelarPorPausaRecorrencia();
        cartao.CancelarPorPausaRecorrencia();

        futura.StatusContaId.Should().Be(StatusConta.CanceladaId);
        futura.CanceladaPorPausaRecorrencia.Should().BeTrue();
        pendente.StatusContaId.Should().Be(StatusConta.PendenteId, "a pausa só atinge ocorrências futuras");
        pendente.CanceladaPorPausaRecorrencia.Should().BeFalse();
        cartao.StatusContaId.Should().Be(StatusConta.CanceladaId);

        futura.RetomarAposPausaRecorrencia();
        cartao.RetomarAposPausaRecorrencia();

        futura.StatusContaId.Should().Be(StatusConta.FuturoId);
        futura.CanceladaPorPausaRecorrencia.Should().BeFalse();
        cartao.StatusContaId.Should().Be(StatusConta.EmFaturaId);
    }

    [Fact]
    public void RetomarAposPausa_ContaCanceladaPeloUsuario_ContinuaCancelada()
    {
        var conta = new ContaPagarBuilder().ComStatusContaId(StatusConta.FuturoId).Build();
        conta.Cancelar();

        conta.RetomarAposPausaRecorrencia();

        conta.StatusContaId.Should().Be(StatusConta.CanceladaId);
    }

    [Fact]
    public void RemoverDaFatura_CancelaEMarcaARemocao()
    {
        var conta = new ContaPagarBuilder().ComCartaoId(Guid.NewGuid()).ComStatusContaId(StatusConta.EmFaturaId).Build();

        conta.RemoverDaFatura();

        conta.StatusContaId.Should().Be(StatusConta.CanceladaId);
        conta.RemovidaDaFatura.Should().BeTrue();
    }

    [Fact]
    public void VincularFaturaCartao_ExigeFaturaEReatribuirPodeLimpar()
    {
        var conta = new ContaPagarBuilder().ComCartaoId(Guid.NewGuid()).Build();
        var fatura = Guid.NewGuid();

        conta.Invoking(c => c.VincularFaturaCartao(Guid.Empty)).Should().Throw<ArgumentException>();
        conta.VincularFaturaCartao(fatura);
        conta.FaturaCartaoId.Should().Be(fatura);
        conta.EhContaDaFatura.Should().BeFalse("compra de cartão vinculada à fatura não é a conta da fatura");

        conta.ReatribuirFaturaCartao(null);
        conta.FaturaCartaoId.Should().BeNull();
    }

    [Fact]
    public void VincularContaContraria_ExigeContaEDesvincularLimpa()
    {
        var conta = new ContaPagarBuilder().Build();
        var contraria = Guid.NewGuid();

        conta.Invoking(c => c.VincularContaContraria(Guid.Empty, TipoContaVinculada.Receber)).Should().Throw<ArgumentException>();
        conta.VincularContaContraria(contraria, TipoContaVinculada.Receber);
        conta.ContaVinculadaId.Should().Be(contraria);
        conta.TipoContaVinculada.Should().Be(TipoContaVinculada.Receber);

        conta.DesvincularContaContraria();
        conta.ContaVinculadaId.Should().BeNull();
        conta.TipoContaVinculada.Should().BeNull();
    }

    [Fact]
    public void VincularRecorrencia_ExigeRegraEContaEditavel()
    {
        var conta = new ContaPagarBuilder().Build();
        var regra = Guid.NewGuid();

        conta.Invoking(c => c.VincularRecorrencia(Guid.Empty)).Should().Throw<ArgumentException>();
        conta.VincularRecorrencia(regra);
        conta.EhRecorrente.Should().BeTrue();
        conta.RegraRecorrenciaId.Should().Be(regra);

        var liquidada = new ContaPagarBuilder().Liquidada().Build();
        liquidada.Invoking(c => c.VincularRecorrencia(regra)).Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void CriarParcelasCartaoImportadas_ComecaNaParcelaAtualEAvancaVencimentoPeloDiaDoCartao()
    {
        var cartao = Guid.NewGuid();
        var categoria = Guid.NewGuid();

        var parcelas = ContaPagar.CriarParcelasCartaoImportadas(
            dataEmissaoParcelaAtual: new DateOnly(2026, 1, 31),
            pagadorId: null,
            recebedorId: Guid.NewGuid(),
            formaPagamentoId: Guid.NewGuid(),
            cartaoId: cartao,
            valorParcela: 50m,
            numeroParcelaAtual: 3,
            quantidadeParcelas: 5,
            descricao: "Loja",
            observacao: null,
            ehRecorrente: false,
            regraRecorrenciaId: null,
            rateiosParcela: [RateioPlano.Create(categoria, 50m)],
            dataVencimentoParcelaAtual: new DateOnly(2026, 2, 28),
            dataCompra: new DateOnly(2025, 11, 20),
            diaVencimentoFatura: 31);

        parcelas.Select(p => p.NumeroParcela).Should().Equal(3, 4, 5);
        parcelas.Select(p => p.DataVencimento).Should().Equal(
            new DateOnly(2026, 2, 28), new DateOnly(2026, 3, 31), new DateOnly(2026, 4, 30));
        parcelas.Should().OnlyContain(p =>
            p.StatusContaId == StatusConta.EmFaturaId && p.Origem == OrigemLancamento.Importacao &&
            p.CartaoId == cartao && p.ValorLiquido == 50m && p.QuantidadeParcelas == 5);
        parcelas.Select(p => p.GrupoParcelamentoId).Distinct().Should().ContainSingle().Which.Should().NotBeNull();
        parcelas.Select(p => p.Descricao).Should().OnlyHaveUniqueItems();
    }

    [Theory]
    [InlineData(0, 3)]
    [InlineData(4, 3)]
    public void CriarParcelasCartaoImportadas_ParcelaAtualInvalida_EhRecusada(int atual, int total)
    {
        var criar = () => ContaPagar.CriarParcelasCartaoImportadas(
            new DateOnly(2026, 1, 10), null, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 10m, atual, total,
            "Loja", null, false, null, [RateioPlano.Create(Guid.NewGuid(), 10m)], new DateOnly(2026, 2, 10));

        criar.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void CriarParcelasCartaoImportadas_RateioQueNaoFechaAParcela_EhRecusado()
    {
        var criar = () => ContaPagar.CriarParcelasCartaoImportadas(
            new DateOnly(2026, 1, 10), null, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 10m, 1, 2,
            "Loja", null, false, null, [RateioPlano.Create(Guid.NewGuid(), 9m)], new DateOnly(2026, 2, 10));

        criar.Should().Throw<ArgumentException>();
    }
}
