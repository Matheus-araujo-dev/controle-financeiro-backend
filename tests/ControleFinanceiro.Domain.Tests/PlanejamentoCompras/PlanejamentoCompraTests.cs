using ControleFinanceiro.Domain.PlanejamentoCompras;
using FluentAssertions;

namespace ControleFinanceiro.Domain.Tests.PlanejamentoCompras;

public sealed class PlanejamentoCompraTests
{
    [Fact]
    public void Criar_QuandoValorEstimadoNaoForPositivo_DeveFalhar()
    {
        var action = () => PlanejamentoCompra.Criar(
            "Notebook novo",
            "Compra planejada",
            0m,
            new DateOnly(2026, 5, 10),
            PrioridadePlanejamentoCompra.Alta,
            true,
            6,
            Guid.NewGuid(),
            Guid.NewGuid(),
            null,
            "Aguardar promocao");

        action.Should().Throw<ArgumentOutOfRangeException>()
            .WithParameterName("valorEstimado");
    }

    [Fact]
    public void Criar_QuandoQuantidadeParcelasInformadaForMenorQueDois_DeveFalhar()
    {
        var action = () => PlanejamentoCompra.Criar(
            "Notebook novo",
            "Compra planejada",
            3500m,
            new DateOnly(2026, 5, 10),
            PrioridadePlanejamentoCompra.Alta,
            true,
            1,
            Guid.NewGuid(),
            Guid.NewGuid(),
            null,
            "Aguardar promocao");

        action.Should().Throw<ArgumentOutOfRangeException>()
            .WithParameterName("quantidadeParcelasDesejada");
    }

    [Fact]
    public void Criar_QuandoPayloadValido_DeveNormalizarCampos()
    {
        var contaGerencialId = Guid.NewGuid();
        var pagadorId = Guid.NewGuid();

        var planejamento = PlanejamentoCompra.Criar(
            "  Notebook novo  ",
            "  Troca do equipamento principal  ",
            3500.129m,
            new DateOnly(2026, 5, 10),
            PrioridadePlanejamentoCompra.Alta,
            false,
            6,
            contaGerencialId,
            pagadorId,
            "  https://loja.exemplo.com/produto/notebook  ",
            "  Comprar na Black Friday  ");

        planejamento.Titulo.Should().Be("Notebook novo");
        planejamento.Descricao.Should().Be("Troca do equipamento principal");
        planejamento.ValorEstimado.Should().Be(3500.13m);
        planejamento.Parcelavel.Should().BeFalse();
        planejamento.QuantidadeParcelasDesejada.Should().BeNull();
        planejamento.ContaGerencialId.Should().Be(contaGerencialId);
        planejamento.PagadorId.Should().Be(pagadorId);
        planejamento.Link.Should().Be("https://loja.exemplo.com/produto/notebook");
        planejamento.Observacao.Should().Be("Comprar na Black Friday");
    }

    [Fact]
    public void Criar_QuandoLinkNaoForAbsoluto_DeveFalhar()
    {
        var action = () => PlanejamentoCompra.Criar(
            "Notebook novo",
            "Compra planejada",
            3500m,
            new DateOnly(2026, 5, 10),
            PrioridadePlanejamentoCompra.Alta,
            true,
            6,
            Guid.NewGuid(),
            Guid.NewGuid(),
            "produto/notebook",
            "Aguardar promocao");

        action.Should().Throw<ArgumentException>()
            .WithParameterName("link");
    }

    [Fact]
    public void ReverterParaPlanejada_DeveLimparVinculoComContaPagarEGerarStatusPlanejada()
    {
        var planejamento = PlanejamentoCompra.Criar(
            "Notebook novo",
            "Compra planejada",
            3500m,
            new DateOnly(2026, 5, 10),
            PrioridadePlanejamentoCompra.Alta,
            true,
            6,
            Guid.NewGuid(),
            Guid.NewGuid(),
            null,
            "Aguardar promocao");

        planejamento.MarcarComoConvertidaEmContaPagar(Guid.NewGuid(), DateTime.UtcNow);
        planejamento.ReverterParaPlanejada(contaGeradaCancelada: true);

        planejamento.Status.Should().Be(StatusPlanejamentoCompra.Planejada);
        planejamento.ContaPagarGeradaId.Should().BeNull();
        planejamento.ConvertidaEmContaPagarEmUtc.Should().BeNull();
    }

    [Fact]
    public void CancelarPlanejamento_DeveLimparVinculoComContaPagarEManterStatusCancelada()
    {
        var planejamento = PlanejamentoCompra.Criar(
            "Notebook novo",
            "Compra planejada",
            3500m,
            new DateOnly(2026, 5, 10),
            PrioridadePlanejamentoCompra.Alta,
            true,
            6,
            Guid.NewGuid(),
            Guid.NewGuid(),
            null,
            "Aguardar promocao");

        planejamento.MarcarComoConvertidaEmContaPagar(Guid.NewGuid(), DateTime.UtcNow);
        planejamento.CancelarPlanejamento(contaGeradaCancelada: true);

        planejamento.Status.Should().Be(StatusPlanejamentoCompra.Cancelada);
        planejamento.ContaPagarGeradaId.Should().BeNull();
        planejamento.ConvertidaEmContaPagarEmUtc.Should().BeNull();
    }

    [Fact]
    public void ReverterOuCancelar_CompraConvertidaComContaAtiva_EhRecusado()
    {
        var planejamento = CriarComLink(null);
        planejamento.MarcarComoConvertidaEmContaPagar(Guid.NewGuid(), new DateTime(2026, 5, 1, 12, 0, 0, DateTimeKind.Utc));

        planejamento.Invoking(p => p.ReverterParaPlanejada()).Should().Throw<InvalidOperationException>();
        planejamento.Invoking(p => p.CancelarPlanejamento()).Should().Throw<InvalidOperationException>();
        planejamento.Status.Should().Be(StatusPlanejamentoCompra.Comprada);
        planejamento.ContaPagarGeradaId.Should().NotBeNull();
        planejamento.ConvertidaEmContaPagarEmUtc.Should().Be(new DateTime(2026, 5, 1, 12, 0, 0, DateTimeKind.Utc));
    }

    [Fact]
    public void Criar_SempreNascePlanejada_EAtualizarNaoMudaOStatus()
    {
        var planejamento = CriarComLink(null);
        planejamento.Status.Should().Be(StatusPlanejamentoCompra.Planejada);
        planejamento.CancelarPlanejamento();

        planejamento.Atualizar("Notebook", null, 3000m, null, PrioridadePlanejamentoCompra.Media, false, null,
            planejamento.ContaGerencialId, planejamento.PagadorId, null, null);

        planejamento.Status.Should().Be(StatusPlanejamentoCompra.Cancelada);
    }

    [Theory]
    [InlineData("javascript:alert(document.cookie)")]
    [InlineData("data:text/html,<script>alert(1)</script>")]
    [InlineData("file:///etc/passwd")]
    [InlineData("ftp://loja.exemplo.com/produto")]
    [InlineData("vbscript:msgbox(1)")]
    public void Criar_QuandoLinkNaoForHttpOuHttps_DeveFalhar(string link)
    {
        var action = () => CriarComLink(link);

        action.Should().Throw<ArgumentException>()
            .WithParameterName("link");
    }

    [Theory]
    [InlineData("https://loja.exemplo.com/produto/notebook")]
    [InlineData("http://loja.exemplo.com/produto/notebook")]
    [InlineData("HTTPS://LOJA.EXEMPLO.COM/produto")]
    public void Criar_QuandoLinkForHttpOuHttps_DeveAceitar(string link)
    {
        var planejamento = CriarComLink(link);

        planejamento.Link.Should().Be(link);
    }

    private static PlanejamentoCompra CriarComLink(string? link) =>
        PlanejamentoCompra.Criar(
            "Notebook novo",
            "Compra planejada",
            3500m,
            new DateOnly(2026, 5, 10),
            PrioridadePlanejamentoCompra.Alta,
            true,
            6,
            Guid.NewGuid(),
            Guid.NewGuid(),
            link,
            null);
}
