using ControleFinanceiro.Domain.Financeiro;
using ControleFinanceiro.SharedKernel.Common;
using FluentAssertions;

namespace ControleFinanceiro.Domain.Tests.Financeiro;

public sealed class OcorrenciaRecorrenteFaturaTests
{
    private static ContaPagar CriarContaPagar(OrigemLancamento origem, Guid? regraId, Guid? cartaoId = null, Guid? status = null) =>
        ContaPagar.Criar(
            numeroDocumento: null,
            dataEmissao: new DateOnly(2026, 4, 5),
            pagadorId: Guid.NewGuid(),
            recebedorId: Guid.NewGuid(),
            dataVencimento: new DateOnly(2026, 4, 20),
            formaPagamentoId: Guid.NewGuid(),
            cartaoId: cartaoId,
            contaBancariaId: null,
            valorOriginal: 100m,
            valorDesconto: 0m,
            valorJuros: 0m,
            valorMulta: 0m,
            quantidadeParcelas: 1,
            numeroParcela: 1,
            grupoParcelamentoId: null,
            origemCompraPlanejadaId: null,
            descricao: "Assinatura",
            observacao: null,
            statusContaId: status ?? StatusConta.PendenteId,
            ehRecorrente: regraId.HasValue,
            regraRecorrenciaId: regraId,
            origem: origem,
            rateios: [RateioPlano.CreateSigned(Guid.NewGuid(), 100m)]);

    private static ContaReceber CriarContaReceber(OrigemLancamento origem, Guid? regraId) =>
        ContaReceber.Criar(
            numeroDocumento: null,
            dataEmissao: new DateOnly(2026, 4, 5),
            recebedorId: Guid.NewGuid(),
            pagadorId: Guid.NewGuid(),
            dataVencimento: new DateOnly(2026, 4, 20),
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
            descricao: "Aluguel",
            observacao: null,
            statusContaId: StatusConta.PendenteId,
            ehRecorrente: regraId.HasValue,
            regraRecorrenciaId: regraId,
            origem: origem,
            rateios: [RateioPlano.CreateSigned(Guid.NewGuid(), 100m)]);

    // INT-09: a ocorrência gerada pela regra carrega a competência que a identifica (índice único).
    [Fact]
    public void OcorrenciaGeradaPelaRegra_RegistraCompetenciaDoVencimento()
    {
        CriarContaPagar(OrigemLancamento.Recorrencia, Guid.NewGuid()).CompetenciaRecorrencia
            .Should().Be(new DateOnly(2026, 4, 1));
        CriarContaReceber(OrigemLancamento.Recorrencia, Guid.NewGuid()).CompetenciaRecorrencia
            .Should().Be(new DateOnly(2026, 4, 1));
    }

    [Fact]
    public void ContaDeOrigemOuAvulsa_NaoRegistraCompetenciaDeRecorrencia()
    {
        CriarContaPagar(OrigemLancamento.Manual, Guid.NewGuid()).CompetenciaRecorrencia.Should().BeNull();
        CriarContaPagar(OrigemLancamento.Manual, null).CompetenciaRecorrencia.Should().BeNull();
        CriarContaReceber(OrigemLancamento.Manual, Guid.NewGuid()).CompetenciaRecorrencia.Should().BeNull();
    }

    // INT-10: remover da fatura uma ocorrência recorrente cancela (não apaga) e marca a remoção.
    [Fact]
    public void RemoverDaFatura_CancelaEMarcaComoRemovida()
    {
        var conta = CriarContaPagar(OrigemLancamento.Recorrencia, Guid.NewGuid(), Guid.NewGuid(), StatusConta.EmFaturaId);

        conta.RemoverDaFatura();

        conta.StatusContaId.Should().Be(StatusConta.CanceladaId);
        conta.RemovidaDaFatura.Should().BeTrue();
    }

    [Fact]
    public void RemoverDaFatura_ContaLiquidada_Falha()
    {
        var conta = CriarContaPagar(OrigemLancamento.Recorrencia, Guid.NewGuid(), Guid.NewGuid(), StatusConta.EmFaturaId);
        conta.Liquidar(new DateOnly(2026, 4, 20), Guid.NewGuid(), StatusConta.LiquidadaId);

        var acao = () => conta.RemoverDaFatura();

        acao.Should().Throw<InvalidOperationException>();
    }
}
