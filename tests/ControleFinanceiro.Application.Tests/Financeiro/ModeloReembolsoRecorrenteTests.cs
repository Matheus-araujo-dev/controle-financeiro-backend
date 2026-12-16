using ControleFinanceiro.Application.Financeiro.Reembolsos;
using ControleFinanceiro.Domain.Financeiro;
using FluentAssertions;

namespace ControleFinanceiro.Application.Tests.Financeiro;

public sealed class ModeloReembolsoRecorrenteTests
{
    private static ModeloReembolsoRecorrente Modelo(int dia, int deslocamento = 0) => new(
        Guid.NewGuid(), [Guid.NewGuid()], null, Guid.NewGuid(), 272m, dia, deslocamento,
        new DateOnly(2026, 12, 1), "Reembolso", null, [new RateioModeloReembolso(Guid.NewGuid(), 272m)]);

    [Theory]
    [InlineData(2027, 2, 31, 28)]
    [InlineData(2028, 2, 31, 29)]
    [InlineData(2027, 4, 31, 30)]
    [InlineData(2027, 1, 15, 15)]
    public void Vencimento_DiaFixoLimitadoAoFimDoMes(int ano, int mes, int dia, int esperado) =>
        Modelo(dia).VencimentoDaOcorrencia(new DateOnly(ano, mes, 1)).Should().Be(new DateOnly(ano, mes, esperado));

    [Fact]
    public void Vencimento_PreservaDeslocamentoDeMes() =>
        Modelo(10, 1).VencimentoDaOcorrencia(new DateOnly(2027, 1, 1)).Should().Be(new DateOnly(2027, 2, 10));

    [Fact]
    public void Serializacao_IdaEVolta()
    {
        var modelo = Modelo(15);
        var lido = ModeloReembolsoRecorrente.Ler(modelo.Serializar())!;
        lido.ValorTotal.Should().Be(272m);
        lido.DiaVencimento.Should().Be(15);
        ModeloReembolsoRecorrente.Ler(null).Should().BeNull();
        ModeloReembolsoRecorrente.MesesEntre(new DateOnly(2026, 12, 1), new DateOnly(2027, 2, 1)).Should().Be(2);
    }

    [Fact]
    public void StatusInicial_MesAtualPendente_SeguintesFuturo()
    {
        var hoje = new DateOnly(2026, 12, 16);
        ReembolsoRecorrenteService.StatusInicial(new DateOnly(2026, 12, 15), hoje).Should().Be(StatusConta.PendenteId);
        ReembolsoRecorrenteService.StatusInicial(new DateOnly(2027, 1, 15), hoje).Should().Be(StatusConta.FuturoId);
    }
}
