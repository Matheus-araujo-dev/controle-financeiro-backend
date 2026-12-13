using ControleFinanceiro.Application.Conciliacao;
using FluentAssertions;
namespace ControleFinanceiro.Application.Tests.Conciliacao;
public sealed class FaturaMatchingTests
{
    private static CompraComparavel Compra(decimal value, string name = "LOJA", int parcela = 2) => new(Guid.NewGuid(), new DateOnly(2026, 9, 1), name, value, parcela, 3);
    [Fact]
    public void CentavoDiferente_EncontraMasInformaAjuste()
    {
        var bank = Compra(33.33m); var account = Compra(33.34m);
        var result = FaturaMatching.Encontrar(bank, [account]);
        result.Should().ContainSingle(); result[0].Diferenca.Should().Be(-0.01m);
        result[0].CorrespondenciaClara.Should().BeTrue();
    }
    [Fact]
    public void CandidatosIguais_NaoEscolheArbitrariamente()
    {
        var result = FaturaMatching.Encontrar(Compra(33.33m), [Compra(33.33m), Compra(33.33m)]);
        result.Should().HaveCount(2); result.Should().OnlyContain(x => !x.CorrespondenciaClara);
    }
    [Fact]
    public void SinalDiferente_NaoEhCandidato()
    {
        FaturaMatching.Encontrar(Compra(33.33m), [Compra(-33.33m)]).Should().BeEmpty();
    }
    [Fact]
    public void ParcelaDiferente_EhCandidatoAConferir_NuncaPreSelecionado()
    {
        // R2-IMP-15: compra lançada à vista e parcelada pelo banco é oferecida, mas só "a conferir".
        var resultado = FaturaMatching.Encontrar(Compra(33.33m), [Compra(33.33m, parcela: 3)]);
        resultado.Should().ContainSingle();
        resultado[0].ParcelamentoDivergente.Should().BeTrue();
        resultado[0].CorrespondenciaClara.Should().BeFalse();
    }
    [Fact]
    public void MesmoValorSemIdentidade_SoEhClaroNaMesmaData()
    {
        // R2-IMP-17: valor igual em estabelecimentos diferentes, a dois dias, não é pré-selecionado.
        var item = new CompraComparavel(Guid.NewGuid(), new DateOnly(2026, 9, 3), "PADARIA CENTRAL", 50m, 1, 1);
        var outraLoja = new CompraComparavel(Guid.NewGuid(), new DateOnly(2026, 9, 1), "POSTO SHELL", 50m, 1, 1);
        var mesmaData = outraLoja with { Id = Guid.NewGuid(), Data = new DateOnly(2026, 9, 3) };
        FaturaMatching.Encontrar(item, [outraLoja]).Should().OnlyContain(x => !x.CorrespondenciaClara);
        FaturaMatching.Encontrar(item, [mesmaData]).Should().ContainSingle().Which.CorrespondenciaClara.Should().BeTrue();
    }
    [Fact]
    public void PrefixoDeIntermediador_NaoImpedeIdentidade()
    {
        var item = new CompraComparavel(Guid.NewGuid(), new DateOnly(2026, 9, 3), "PAG*PADARIACENTRAL", 50m, 1, 1);
        var conta = new CompraComparavel(Guid.NewGuid(), new DateOnly(2026, 9, 1), "Padaria Central", 50m, 1, 1);
        FaturaMatching.Encontrar(item, [conta]).Should().ContainSingle().Which.CorrespondenciaClara.Should().BeTrue();
    }
    [Theory]
    [InlineData("MP*MERCADINHO", "MERCADINHO")]
    [InlineData("PAG*LOJA DO ZE 03/10", "LOJA DO ZE")]
    [InlineData("Magazine Parcela 2 de 6", "MAGAZINE")]
    [InlineData("NETFLIX.COM ago 26", "NETFLIX COM")]
    public void ChaveDoEstabelecimento_IgnoraIntermediadorEParcela(string descricao, string outra)
    {
        EstabelecimentoKey.Normalizar(descricao).Should().Be(EstabelecimentoKey.Normalizar(outra));
    }
    [Theory]
    [InlineData("OUTRA LOJA", "LOJA", false)]
    [InlineData("PADARIA CENTRAL", "PADARIA CENTRAL LTDA", true)]
    [InlineData("PADARIACENTRAL", "PADARIA CENTRAL", true)]
    [InlineData("POSTO SHELL", "POSTO IPIRANGA", false)]
    public void MesmoEstabelecimento_ExigeSemelhancaForte(string a, string b, bool esperado)
    {
        FaturaMatching.MesmoEstabelecimento(EstabelecimentoKey.Normalizar(a), EstabelecimentoKey.Normalizar(b)).Should().Be(esperado);
    }
    [Theory]
    [InlineData(33.38, 1)]
    [InlineData(33.39, 0)]
    public void ToleranciaAbsoluta_RespeitaLimite(decimal value, int expected)
    {
        FaturaMatching.Encontrar(Compra(33.33m), [Compra(value)]).Should().HaveCount(expected);
    }
    [Fact]
    public void AliasAprendido_ReconheceTituloDiferente()
    {
        FaturaMatching.Encontrar(Compra(33.33m, "ASAAS*NEXTFITago 26"), [Compra(33.34m, "Sistema do pilates")], "Sistema do pilates")
            .Single().CorrespondenciaClara.Should().BeTrue();
        EstabelecimentoKey.Normalizar("ASAAS*NEXTFITago 26").Should().Be(EstabelecimentoKey.Normalizar("ASAAS*NEXTFITset 26"));
        EstabelecimentoKey.Normalizar("ASAAS*OUTROset 26").Should().NotBe(EstabelecimentoKey.Normalizar("ASAAS*NEXTFITset 26"));
    }
    [Fact]
    public void ParcelaEmAndamento_ComDataDoBancoDiferente_EncontraPelaIdentidade()
    {
        var conta = Compra(33.33m, "Tênis", parcela: 6) with { Data = new DateOnly(2026, 4, 5), QuantidadeParcelas = 10 };
        var item = Compra(33.33m, "Tênis", parcela: 6) with { Data = new DateOnly(2026, 9, 5), QuantidadeParcelas = 10 };
        FaturaMatching.Encontrar(item, [conta]).Should().ContainSingle().Which.CorrespondenciaClara.Should().BeTrue();
        FaturaMatching.Encontrar(item with { Descricao = "Outra loja" }, [conta]).Should().BeEmpty();
    }
    [Fact]
    public void UnicoCanditatoComEscoreAlto_SemIdentidade_CorrespondenciaClara()
    {
        FaturaMatching.Encontrar(Compra(33.33m, "OUTRA LOJA"), [Compra(33.33m)]).Single().CorrespondenciaClara.Should().BeTrue();
    }

    [Fact]
    public void MultiplosCandidatos_SemIdentidade_PedemRevisao()
    {
        var result = FaturaMatching.Encontrar(Compra(33.33m, "OUTRA LOJA"), [Compra(33.33m, "A"), Compra(33.33m, "B")]);
        result.Should().HaveCount(2);
        result.Should().OnlyContain(x => !x.CorrespondenciaClara);
    }
}
