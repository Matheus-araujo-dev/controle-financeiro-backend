using ControleFinanceiro.Domain.Financeiro;
using FluentAssertions;

namespace ControleFinanceiro.Domain.Tests.Financeiro;

public sealed class ContaPagarTests
{
    [Fact]
    public void Criar_QuandoCompraEmCartaoTiverEstorno_DevePermitirValorLiquidoNegativo()
    {
        var conta = ContaPagar.Criar(
            numeroDocumento: null,
            dataEmissao: new DateOnly(2026, 4, 4),
            pagadorId: null,
            recebedorId: Guid.NewGuid(),
            dataVencimento: new DateOnly(2026, 4, 13),
            formaPagamentoId: Guid.NewGuid(),
            cartaoId: Guid.NewGuid(),
            contaBancariaId: null,
            valorOriginal: -12.96m,
            valorDesconto: 0m,
            valorJuros: 0m,
            valorMulta: 0m,
            quantidadeParcelas: 1,
            numeroParcela: 1,
            grupoParcelamentoId: null,
            origemCompraPlanejadaId: null,
            descricao: "Estorno no cartao",
            observacao: null,
            statusContaId: StatusConta.PendenteId,
            ehRecorrente: false,
            regraRecorrenciaId: null,
            origem: OrigemLancamento.Importacao,
            rateios: new[]
            {
                RateioPlano.CreateSigned(Guid.NewGuid(), -12.96m)
            });

        conta.ValorLiquido.Should().Be(-12.96m);
        conta.Rateios.Should().ContainSingle();
        conta.Rateios.Single().Valor.Should().Be(-12.96m);
    }

    [Fact]
    public void Criar_QuandoContaOperacionalTiverValorNegativo_DeveFalhar()
    {
        var action = () => ContaPagar.Criar(
            numeroDocumento: null,
            dataEmissao: new DateOnly(2026, 4, 4),
            pagadorId: null,
            recebedorId: Guid.NewGuid(),
            dataVencimento: new DateOnly(2026, 4, 10),
            formaPagamentoId: Guid.NewGuid(),
            cartaoId: null,
            contaBancariaId: null,
            valorOriginal: -10m,
            valorDesconto: 0m,
            valorJuros: 0m,
            valorMulta: 0m,
            quantidadeParcelas: 1,
            numeroParcela: 1,
            grupoParcelamentoId: null,
            origemCompraPlanejadaId: null,
            descricao: "Conta negativa",
            observacao: null,
            statusContaId: StatusConta.PendenteId,
            ehRecorrente: false,
            regraRecorrenciaId: null,
            origem: OrigemLancamento.Manual,
            rateios: new[]
            {
                RateioPlano.CreateSigned(Guid.NewGuid(), -10m)
            });

        action.Should().Throw<ArgumentException>()
            .WithMessage("*Valor liquido deve ser maior que zero para contas operacionais.*");
    }

    [Fact]
    public void Criar_QuandoRateiosNaoFecharemValorLiquido_DeveFalhar()
    {
        var rateios = new[]
        {
            RateioPlano.Create(Guid.NewGuid(), 50m),
            RateioPlano.Create(Guid.NewGuid(), 49.99m)
        };

        var action = () => ContaPagar.Criar(
            numeroDocumento: "NF-100",
            dataEmissao: new DateOnly(2026, 4, 4),
            pagadorId: null,
            recebedorId: Guid.NewGuid(),
            dataVencimento: new DateOnly(2026, 4, 10),
            formaPagamentoId: Guid.NewGuid(),
            cartaoId: null,
            contaBancariaId: null,
            valorOriginal: 100m,
            valorDesconto: 0m,
            valorJuros: 0m,
            valorMulta: 0m,
            quantidadeParcelas: 1,
            numeroParcela: 1,
            grupoParcelamentoId: null,
            origemCompraPlanejadaId: null,
            descricao: "Fornecedor",
            observacao: null,
            statusContaId: StatusConta.PendenteId,
            ehRecorrente: false,
            regraRecorrenciaId: null,
            origem: OrigemLancamento.Manual,
            rateios: rateios);

        action.Should().Throw<ArgumentException>()
            .WithParameterName("rateios");
    }

    [Fact]
    public void CriarParcelas_DeveDistribuirCentavosSemPerderFechamento()
    {
        var parcelas = ContaPagar.CriarParcelas(
            numeroDocumento: "NF-200",
            dataEmissao: new DateOnly(2026, 4, 4),
            pagadorId: null,
            recebedorId: Guid.NewGuid(),
            dataVencimento: new DateOnly(2026, 4, 10),
            formaPagamentoId: Guid.NewGuid(),
            cartaoId: null,
            contaBancariaId: null,
            valorOriginal: 100m,
            valorDesconto: 0m,
            valorJuros: 0m,
            valorMulta: 0.01m,
            quantidadeParcelas: 3,
            origemCompraPlanejadaId: null,
            descricao: "Parcela",
            observacao: null,
            statusContaId: StatusConta.PendenteId,
            ehRecorrente: false,
            regraRecorrenciaId: null,
            origem: OrigemLancamento.Manual,
            rateios: new[]
            {
                RateioPlano.Create(Guid.NewGuid(), 60.01m),
                RateioPlano.Create(Guid.NewGuid(), 40m)
            });

        parcelas.Should().HaveCount(3);
        parcelas.Select(x => x.NumeroParcela).Should().ContainInOrder(1, 2, 3);
        parcelas.Select(x => x.GrupoParcelamentoId).Distinct().Should().HaveCount(1);
        parcelas.Sum(x => x.ValorLiquido).Should().Be(100.01m);
        parcelas.Last().ValorLiquido.Should().Be(33.35m);
        parcelas.All(x => x.Rateios.Sum(rateio => rateio.Valor) == x.ValorLiquido).Should().BeTrue();
    }

    [Fact]
    public void CriarParcelasCartao_DeveAtualizarDescricaoComNumeroDaParcelaCorrente()
    {
        var parcelas = ContaPagar.CriarParcelasCartao(
            numeroDocumento: "NF-300",
            dataEmissao: new DateOnly(2026, 4, 8),
            pagadorId: null,
            recebedorId: Guid.NewGuid(),
            formaPagamentoId: Guid.NewGuid(),
            cartaoId: Guid.NewGuid(),
            valorOriginal: 300m,
            valorDesconto: 0m,
            valorJuros: 0m,
            valorMulta: 0m,
            quantidadeParcelas: 3,
            origemCompraPlanejadaId: null,
            descricao: "Cadeira DT3 ErgoOne 1/3",
            observacao: null,
            statusContaId: StatusConta.PendenteId,
            ehRecorrente: false,
            regraRecorrenciaId: null,
            origem: OrigemLancamento.Manual,
            rateios:
            [
                RateioPlano.Create(Guid.NewGuid(), 300m)
            ],
            diaFechamentoFatura: 5,
            diaVencimentoFatura: 15);

        parcelas.Select(x => x.Descricao).Should().ContainInOrder(
            "Cadeira DT3 ErgoOne 1/3",
            "Cadeira DT3 ErgoOne 2/3",
            "Cadeira DT3 ErgoOne 3/3");
        parcelas.Select(x => x.NumeroParcela).Should().ContainInOrder(1, 2, 3);
    }

    [Fact]
    public void Liquidar_DeveAtualizarStatusDataEContaBancaria()
    {
        var conta = ContaPagar.Criar(
            numeroDocumento: null,
            dataEmissao: new DateOnly(2026, 4, 4),
            pagadorId: null,
            recebedorId: Guid.NewGuid(),
            dataVencimento: new DateOnly(2026, 4, 10),
            formaPagamentoId: Guid.NewGuid(),
            cartaoId: null,
            contaBancariaId: null,
            valorOriginal: 100m,
            valorDesconto: 5m,
            valorJuros: 0m,
            valorMulta: 0m,
            quantidadeParcelas: 1,
            numeroParcela: 1,
            grupoParcelamentoId: null,
            origemCompraPlanejadaId: null,
            descricao: "Liquidacao",
            observacao: null,
            statusContaId: StatusConta.PendenteId,
            ehRecorrente: false,
            regraRecorrenciaId: null,
            origem: OrigemLancamento.Manual,
            rateios: new[]
            {
                RateioPlano.Create(Guid.NewGuid(), 95m)
            });

        var contaBancariaId = Guid.NewGuid();

        conta.Liquidar(new DateOnly(2026, 4, 6), contaBancariaId, StatusConta.LiquidadaId);

        conta.StatusContaId.Should().Be(StatusConta.LiquidadaId);
        conta.DataLiquidacao.Should().Be(new DateOnly(2026, 4, 6));
        conta.ContaBancariaId.Should().Be(contaBancariaId);
    }

    [Fact]
    public void Atualizar_QuandoContaEstiverLiquidada_DeveFalhar()
    {
        var conta = ContaPagar.Criar(
            numeroDocumento: null,
            dataEmissao: new DateOnly(2026, 4, 4),
            pagadorId: null,
            recebedorId: Guid.NewGuid(),
            dataVencimento: new DateOnly(2026, 4, 10),
            formaPagamentoId: Guid.NewGuid(),
            cartaoId: null,
            contaBancariaId: null,
            valorOriginal: 100m,
            valorDesconto: 0m,
            valorJuros: 0m,
            valorMulta: 0m,
            quantidadeParcelas: 1,
            numeroParcela: 1,
            grupoParcelamentoId: null,
            origemCompraPlanejadaId: null,
            descricao: "Atualizacao bloqueada",
            observacao: null,
            statusContaId: StatusConta.PendenteId,
            ehRecorrente: false,
            regraRecorrenciaId: null,
            origem: OrigemLancamento.Manual,
            rateios: new[]
            {
                RateioPlano.Create(Guid.NewGuid(), 100m)
            });

        conta.Liquidar(new DateOnly(2026, 4, 6), Guid.NewGuid(), StatusConta.LiquidadaId);

        var action = () => conta.Atualizar(
            numeroDocumento: null,
            dataEmissao: new DateOnly(2026, 4, 4),
            pagadorId: null,
            recebedorId: conta.RecebedorId,
            dataVencimento: new DateOnly(2026, 4, 10),
            formaPagamentoId: conta.FormaPagamentoId,
            cartaoId: null,
            contaBancariaId: null,
            valorOriginal: 100m,
            valorDesconto: 0m,
            valorJuros: 0m,
            valorMulta: 0m,
            descricao: "Atualizacao bloqueada",
            observacao: null,
            statusContaId: StatusConta.PendenteId,
            rateios: new[]
            {
                RateioPlano.Create(conta.Rateios.Single().ContaGerencialId, 100m)
            });

        action.Should().Throw<InvalidOperationException>()
            .WithMessage("*Não é permitido editar contas liquidadas ou canceladas.*");
    }

    private static ContaPagar CriarContaSimples(decimal valorOriginal = 100m) =>
        ContaPagar.Criar(
            numeroDocumento: null,
            dataEmissao: new DateOnly(2026, 4, 4),
            pagadorId: null,
            recebedorId: Guid.NewGuid(),
            dataVencimento: new DateOnly(2026, 4, 10),
            formaPagamentoId: Guid.NewGuid(),
            cartaoId: null,
            contaBancariaId: null,
            valorOriginal: valorOriginal,
            valorDesconto: 0m,
            valorJuros: 0m,
            valorMulta: 0m,
            quantidadeParcelas: 1,
            numeroParcela: 1,
            grupoParcelamentoId: null,
            origemCompraPlanejadaId: null,
            descricao: "Teste",
            observacao: null,
            statusContaId: StatusConta.PendenteId,
            ehRecorrente: false,
            regraRecorrenciaId: null,
            origem: OrigemLancamento.Manual,
            rateios: [RateioPlano.Create(Guid.NewGuid(), valorOriginal)]);

    [Fact]
    public void Estornar_QuandoParcial_DeveVoltarParaPendente()
    {
        var conta = CriarContaSimples();
        conta.Liquidar(new DateOnly(2026, 4, 6), Guid.NewGuid(), StatusConta.ParcialId);

        conta.Estornar(StatusConta.PendenteId);

        conta.StatusContaId.Should().Be(StatusConta.PendenteId);
        conta.DataLiquidacao.Should().BeNull();
        conta.ContaBancariaId.Should().BeNull();
    }

    [Fact]
    public void Estornar_QuandoNemLiquidadaNemParcial_DeveLancarExcecao()
    {
        var conta = CriarContaSimples();

        var action = () => conta.Estornar(StatusConta.PendenteId);

        action.Should().Throw<InvalidOperationException>()
            .WithMessage("*Apenas contas liquidadas ou com pagamento parcial podem ser estornadas.*");
    }

    [Fact]
    public void DefinirGrupoReembolso_DeveDefinirPropriedade()
    {
        var conta = CriarContaSimples();
        var grupoId = Guid.NewGuid();

        conta.DefinirGrupoReembolso(grupoId);

        conta.GrupoReembolsoId.Should().Be(grupoId);
    }

    [Fact]
    public void DefinirGrupoPagadores_DeveDefinirPropriedade()
    {
        var conta = CriarContaSimples();
        var grupoId = Guid.NewGuid();

        conta.DefinirGrupoPagadores(grupoId);

        conta.GrupoPagadoresId.Should().Be(grupoId);
    }

    [Fact]
    public void CriarParaFatura_DeveCriarContaPagarPendenteSemRateios()
    {
        var recebedorId = Guid.NewGuid();
        var formaPagamentoId = Guid.NewGuid();
        var dataVencimento = new DateOnly(2026, 9, 20);
        const decimal valor = 350m;

        var conta = ContaPagar.CriarParaFatura(recebedorId, dataVencimento, formaPagamentoId, valor, "Fatura Nubank — 2026-08",
            new DateOnly(2026, 9, 1));

        conta.RecebedorId.Should().Be(recebedorId);
        conta.FormaPagamentoId.Should().Be(formaPagamentoId);
        conta.DataVencimento.Should().Be(dataVencimento);
        conta.DataEmissao.Should().Be(new DateOnly(2026, 9, 1));
        conta.ValorLiquido.Should().Be(valor);
        conta.Descricao.Should().Be("Fatura Nubank — 2026-08");
        conta.StatusContaId.Should().Be(StatusConta.PendenteId);
        conta.CartaoId.Should().BeNull();
        conta.FaturaCartaoId.Should().BeNull();
        conta.Rateios.Should().BeEmpty();
    }

    [Fact]
    public void CriarParaFatura_QuandoVinculadaAFatura_DeveDefinirFaturaCartaoId()
    {
        var faturaId = Guid.NewGuid();
        var conta = ContaPagar.CriarParaFatura(Guid.NewGuid(), new DateOnly(2026, 9, 20), Guid.NewGuid(), 100m, "Fatura teste", new DateOnly(2026, 9, 1));

        conta.VincularFaturaCartao(faturaId);

        conta.FaturaCartaoId.Should().Be(faturaId);
    }

    [Fact]
    public void AtualizarValorDaFatura_ContaDaFaturaPendente_AcompanhaOTotal()
    {
        // INT-28: a conta gerada no fechamento acompanha o total da fatura.
        var conta = ContaPagar.CriarParaFatura(Guid.NewGuid(), new DateOnly(2026, 8, 10), Guid.NewGuid(), 2000m, "Fatura", new DateOnly(2026, 8, 1));
        conta.VincularFaturaCartao(Guid.NewGuid());

        conta.AtualizarValorDaFatura(2150.25m);

        conta.EhContaDaFatura.Should().BeTrue();
        conta.ValorOriginal.Should().Be(2150.25m);
        conta.ValorLiquido.Should().Be(2150.25m);
    }

    [Fact]
    public void AtualizarValorDaFatura_ContaLiquidadaOuQueNaoEhDaFatura_Lanca()
    {
        var conta = ContaPagar.CriarParaFatura(Guid.NewGuid(), new DateOnly(2026, 8, 10), Guid.NewGuid(), 2000m, "Fatura", new DateOnly(2026, 8, 1));
        var semFatura = () => conta.AtualizarValorDaFatura(10m);
        semFatura.Should().Throw<InvalidOperationException>();

        conta.VincularFaturaCartao(Guid.NewGuid());
        conta.Liquidar(new DateOnly(2026, 8, 10), Guid.NewGuid(), StatusConta.LiquidadaId);
        var liquidada = () => conta.AtualizarValorDaFatura(10m);
        liquidada.Should().Throw<InvalidOperationException>();
    }
}
