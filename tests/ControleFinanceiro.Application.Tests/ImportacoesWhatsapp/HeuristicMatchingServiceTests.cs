using ControleFinanceiro.Application.ImportacoesWhatsapp;
using FluentAssertions;

namespace ControleFinanceiro.Application.Tests.ImportacoesWhatsapp;

public sealed class HeuristicMatchingServiceTests
{
    private static readonly ContaGerencialHeuristicaData Combustivel = new(Guid.NewGuid(), "1.1", "Combustível", null, null);
    private static readonly ContaGerencialHeuristicaData Impostos = new(Guid.NewGuid(), "1.2", "Impostos", null, null);
    private static readonly ContaGerencialHeuristicaData Transporte = new(Guid.NewGuid(), "1.3", "Transporte", null, null);
    private static readonly ContaGerencialHeuristicaData Supermercado = new(Guid.NewGuid(), "1.4", "Supermercados", null, null);

    private static Guid? Sugerir(string descricao, params ContaGerencialHeuristicaData[] contas) =>
        new HeuristicMatchingService()
            .TentarPredicaoHeuristicaCompraCartao(
                new ImportacaoWhatsappSuggestionPayload(descricao, 10m, null, null, null, null, null, null, null, null, null),
                contas)
            ?.ContaGerencialId;

    [Theory]
    [InlineData("GALERIA DO ROCK")]
    [InlineData("VALE REFEICAO")]
    [InlineData("ALEXANDRE BARBEARIA")]
    public void MarcadorCurto_NaoDeveCasarDentroDeOutraPalavra(string descricao) =>
        Sugerir(descricao, Combustivel, Transporte).Should().BeNull();

    [Fact]
    public void Numero99_SoDeveCasarComoPalavraInteira()
    {
        Sugerir("LOJA 1999 PRESENTES", Transporte).Should().BeNull();
        Sugerir("99 POP CORRIDA", Transporte).Should().Be(Transporte.Id);
    }

    [Fact]
    public void Posto_NaoDeveCasarComContaImpostos()
    {
        Sugerir("POSTO SAO JORGE", Impostos).Should().BeNull();
        Sugerir("POSTO SAO JORGE", Impostos, Combustivel).Should().Be(Combustivel.Id);
    }

    [Theory]
    [InlineData("ALE COMBUSTIVEIS")]
    [InlineData("AUTO POSTO IPIRANGA")]
    public void MarcadoresDeCombustivel_DevemCasarPorPalavra(string descricao) =>
        Sugerir(descricao, Combustivel).Should().Be(Combustivel.Id);

    [Fact]
    public void MarcadorDePrefixo_DeveCasarNoInicioDaPalavra() =>
        Sugerir("SUPERMERCADO BH", Supermercado).Should().Be(Supermercado.Id);
}
