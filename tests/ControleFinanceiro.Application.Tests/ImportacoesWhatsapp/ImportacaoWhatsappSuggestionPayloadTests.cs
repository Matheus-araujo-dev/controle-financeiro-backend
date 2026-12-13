using ControleFinanceiro.Application.ImportacoesWhatsapp;
using FluentAssertions;

namespace ControleFinanceiro.Application.Tests.ImportacoesWhatsapp;

/// <summary>INT-36: datas na descrição não podem virar "parcela X de Y".</summary>
public sealed class ImportacaoWhatsappSuggestionPayloadTests
{
    private static ImportacaoWhatsappSuggestionPayload Payload(string descricao, string? parcela = null, DateOnly? data = null) =>
        new(descricao, 10m, data, null, null, null, null, null, null, null, parcela);

    [Fact]
    public void DescricaoComDataDaCompraNoFim_NaoEhParcelamento()
    {
        Payload("PAG*LOJA 03/12", data: new DateOnly(2026, 12, 3)).GetParcelamentoCompraCartaoInfo().Should().BeNull();
    }

    [Fact]
    public void DescricaoComDataNoMeio_NaoEhParcelamento()
    {
        Payload("PAG*LOJA 03/12 SAO PAULO").GetParcelamentoCompraCartaoInfo().Should().BeNull();
    }

    [Theory]
    [InlineData("Amazon BR 1/10", 1, 10)]
    [InlineData("Cadeira ErgoOne 1/3", 1, 3)]
    [InlineData("ESTADO DE MINAS GERAIS - Parcela 6/8", 6, 8)]
    [InlineData("LOJA X PARC 03/12 SAO PAULO", 3, 12)]
    [InlineData("LOJA X PARCELA 2 DE 5", 2, 5)]
    public void DescricaoComMarcadorOuSufixo_EhParcelamento(string descricao, int atual, int total)
    {
        var info = Payload(descricao, data: new DateOnly(2026, 6, 20)).GetParcelamentoCompraCartaoInfo();

        info.Should().NotBeNull();
        info!.NumeroParcela.Should().Be(atual);
        info.QuantidadeParcelas.Should().Be(total);
    }

    [Fact]
    public void CampoParcelaExplicito_PrevaleceSobreADescricao()
    {
        var info = Payload("PAG*LOJA 03/12", parcela: "2/4", data: new DateOnly(2026, 12, 3)).GetParcelamentoCompraCartaoInfo();

        info.Should().NotBeNull();
        info!.NumeroParcela.Should().Be(2);
        info.QuantidadeParcelas.Should().Be(4);
    }
}

/// <summary>LOG-10: valor e datas do payload não podem depender da cultura do processo.</summary>
public sealed class ImportacaoWhatsappSuggestionPayloadCulturaTests
{
    [Theory]
    [InlineData("en-US")]
    [InlineData("pt-BR")]
    [InlineData("de-DE")]
    public void Parse_ValorEDatasEmTexto_IndependeDaCulturaDoProcesso(string cultura)
    {
        var original = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo(cultura);

            var payload = ImportacaoWhatsappSuggestionPayload.Parse(
                """{"valor":"1.234,56","dataIdentificada":"10/03/2026","dataVencimento":"2026-04-15","periodoInicio":"35.90"}""");

            payload.Valor.Should().Be(1234.56m);
            payload.DataIdentificada.Should().Be(new DateOnly(2026, 3, 10));
            payload.DataVencimento.Should().Be(new DateOnly(2026, 4, 15));
            payload.PeriodoInicio.Should().BeNull();
            ImportacaoWhatsappSuggestionPayload.Parse("""{"valor":"35.90"}""").Valor.Should().Be(35.90m);
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = original;
        }
    }
}
