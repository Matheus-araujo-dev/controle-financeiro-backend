using ControleFinanceiro.Domain.Conciliacao;
using FluentAssertions;

namespace ControleFinanceiro.Domain.Tests.Conciliacao;

/// <summary>ARQ-04: itens só mudam de estado a partir de Pendente e o progresso tem uma implementação só.</summary>
public sealed class ConciliacaoEstadosTests
{
    private static ItemConciliacao Item(string descricao = "Mercado", decimal valor = -50m) =>
        ItemConciliacao.Criar(new DateOnly(2026, 5, 1), descricao, valor, null);

    [Fact]
    public void Conciliar_ItemJaConciliadoComOutraMovimentacao_EhRecusado()
    {
        var item = Item();
        item.Conciliar(Guid.NewGuid());

        item.Invoking(i => i.Conciliar(Guid.NewGuid())).Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void Conciliar_MesmaMovimentacao_EhIdempotente()
    {
        var item = Item();
        var mov = Guid.NewGuid();
        item.Conciliar(mov);

        item.Invoking(i => i.Conciliar(mov)).Should().NotThrow();
        item.MovimentacaoVinculadaId.Should().Be(mov);
    }

    [Fact]
    public void Ignorar_ItemConciliado_EhRecusado()
    {
        var item = Item();
        item.Conciliar(Guid.NewGuid());

        item.Invoking(i => i.Ignorar()).Should().Throw<InvalidOperationException>();
        item.StatusItem.Should().Be(StatusItemConciliacao.Conciliado);
    }

    [Fact]
    public void Conciliar_ItemIgnorado_EhRecusado()
    {
        var item = Item();
        item.Ignorar();

        item.Invoking(i => i.Conciliar(Guid.NewGuid())).Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void Ignorar_DuasVezes_EhIdempotente()
    {
        var item = Item();
        item.Ignorar();

        item.Invoking(i => i.Ignorar()).Should().NotThrow();
    }

    [Theory]
    [InlineData(null, 10)]
    [InlineData("   ", 10)]
    [InlineData("Mercado", 0)]
    public void Criar_DadosInvalidos_EhRecusado(string? descricao, decimal valor)
    {
        var act = () => ItemConciliacao.Criar(new DateOnly(2026, 5, 1), descricao!, valor, null);

        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void ConciliarEIgnorar_AtualizamOProgresso()
    {
        var itens = new[] { Item(), Item("Posto") };
        var conciliacao = Domain.Conciliacao.Conciliacao.Criar("extrato.ofx", FormatoArquivo.Ofx, Guid.NewGuid(),
            new DateOnly(2026, 5, 1), new DateOnly(2026, 5, 1), itens);

        conciliacao.ConciliarItem(itens[0].Id, Guid.NewGuid());
        conciliacao.ItensConciliados.Should().Be(1);
        conciliacao.Status.Should().Be(StatusConciliacao.EmRevisao);

        conciliacao.IgnorarItem(itens[1].Id);
        conciliacao.ItensConciliados.Should().Be(2);
        conciliacao.Status.Should().Be(StatusConciliacao.Concluida);
    }
}
