using ControleFinanceiro.Application.Financeiro.Importacao;
using FluentAssertions;

namespace ControleFinanceiro.Application.Tests.Financeiro.Importacao;

public sealed class CsvFaturaParserTests
{
    [Fact]
    public void Parse_ComCabecalhoNomeado_DeveExtrairItens()
    {
        var csv = string.Join('\n',
            "data,descricao,valor",
            "2026-06-01,Mercado,\"150,50\"",
            "2026-06-02,Farmacia,\"1.200,00\"");

        var resultado = CsvFaturaParser.Parse(csv);

        resultado.AvisoFormato.Should().BeNull();
        resultado.Itens.Should().HaveCount(2);
        resultado.Itens[0].Descricao.Should().Be("Mercado");
        resultado.Itens[0].Valor.Should().Be(150.50m);
        resultado.Itens[1].Valor.Should().Be(1200.00m);
    }

    [Fact]
    public void Parse_ComSeparadorPontoEVirgula_DeveDetectar()
    {
        var csv = "Data;Estabelecimento;Valor\n01/06/2026;Posto;\"99,90\"";

        var resultado = CsvFaturaParser.Parse(csv);

        resultado.Itens.Should().ContainSingle();
        resultado.Itens[0].Descricao.Should().Be("Posto");
        resultado.Itens[0].Valor.Should().Be(99.90m);
    }

    [Theory]
    [InlineData("35.90", "35.90")]
    [InlineData("100.00", "100.00")]
    [InlineData("1234.56", "1234.56")]
    [InlineData("1,234.56", "1234.56")]
    [InlineData("\"1.234,56\"", "1234.56")]
    [InlineData("\"12,5\"", "12.5")]
    [InlineData("\"R$ 1.234\"", "1234")]
    [InlineData("1.234.567", "1234567")]
    [InlineData("45", "45")]
    public void Parse_DeveInterpretarSeparadorDecimalPeloUltimoSeparador(string bruto, string esperado)
    {
        var separador = bruto.Contains(',') && !bruto.StartsWith('"') ? ';' : ',';
        var csv = $"data{separador}descricao{separador}valor\n2026-06-01{separador}Compra{separador}{bruto}";

        var resultado = CsvFaturaParser.Parse(csv);

        resultado.Itens.Should().ContainSingle()
            .Which.Valor.Should().Be(decimal.Parse(esperado, System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public void Parse_MantemEstornoComoItemNegativo_EIgnoraPagamentoELinhasInvalidas()
    {
        // R2-IMP-19: o estorno aparece na revisão (valor negativo); o pagamento da fatura anterior, não.
        var csv = string.Join('\n',
            "data,descricao,valor",
            "2026-06-01,Compra,100.00",
            "2026-06-02,Estorno Loja,-30.00",
            "2026-06-02,PAGAMENTO RECEBIDO,-500.00",
            "data-invalida,Lixo,10.00",
            "2026-06-03,SemValor,abc");

        var resultado = CsvFaturaParser.Parse(csv);

        resultado.Itens.Select(i => (i.Descricao, i.Valor)).Should().Equal(("Compra", 100m), ("Estorno Loja", -30m));
        resultado.AvisoFormato.Should().Contain("estorno");
    }

    [Fact]
    public void Parse_CabecalhoDepoisDeLinhasDeTitulo_EhEncontrado()
    {
        // R2-IMP-20: exportações de banco trazem nome, cartão e período antes do cabeçalho.
        var csv = string.Join('\n',
            "Fatura do cartao final 4242",
            "Titular;CLIENTE EXEMPLO",
            "Periodo;01/04/2026 a 30/04/2026",
            "Data;Lançamento;Categoria;Valor",
            "05/04/2026;PADARIA;Alimentação;\"35,90\"",
            "06/04/2026;POSTO;Transporte;\"120,00\"");

        var resultado = CsvFaturaParser.Parse(csv);

        resultado.AvisoFormato.Should().BeNull();
        resultado.Itens.Select(i => (i.DataTransacao, i.Descricao, i.Valor)).Should().Equal(
            (new DateOnly(2026, 4, 5), "PADARIA", 35.90m), (new DateOnly(2026, 4, 6), "POSTO", 120m));
    }

    [Fact]
    public void Parse_ComprasComSinalNegativo_InverteOsSinais()
    {
        // R2-IMP-20: alguns bancos exportam a compra como débito negativo e o estorno positivo.
        var csv = string.Join('\n',
            "data,descricao,valor",
            "2026-06-01,Mercado,-100.00",
            "2026-06-02,Farmacia,-50.00",
            "2026-06-03,Estorno Mercado,20.00");

        var resultado = CsvFaturaParser.Parse(csv);

        resultado.Itens.Select(i => i.Valor).Should().Equal(100m, 50m, -20m);
        resultado.AvisoFormato.Should().Contain("invertidos");
    }

    [Theory]
    [InlineData("MAGAZINE 03/10", 3, 10)]
    [InlineData("MAGAZINE Parcela 2 de 6", 2, 6)]
    [InlineData("MAGAZINE PARC 2/6", 2, 6)]
    [InlineData("PADARIA 05/03", 1, 1)]
    [InlineData("PADARIA", 1, 1)]
    public void LerParcela_SoAceitaParcelaPossivel(string descricao, int numero, int quantidade)
    {
        CsvFaturaParser.LerParcela(descricao).Should().Be((numero, quantidade));
    }

    [Fact]
    public void Parse_DatasNoFormatoAmericano_SaoReconhecidasEAvisadas()
    {
        var csv = string.Join('\n',
            "date,description,amount",
            "04/25/2026,STORE,10.00",
            "04/26/2026,MARKET,20.00");

        var resultado = CsvFaturaParser.Parse(csv);

        resultado.Itens.Select(i => i.DataTransacao).Should().Equal(new DateOnly(2026, 4, 25), new DateOnly(2026, 4, 26));
        resultado.AvisoFormato.Should().Contain("mês/dia/ano");
    }

    [Theory]
    [InlineData("PAGAMENTO RECEBIDO", true)]
    [InlineData("PAGAMENTO DE FATURA", true)]
    [InlineData("PAGTO*LOJA DO ZE", false)]
    [InlineData("PADARIA", false)]
    public void EhPagamento_NaoConfundeIntermediadorComPagamentoDaFatura(string descricao, bool esperado)
    {
        CsvFaturaParser.EhPagamento(descricao).Should().Be(esperado);
    }

    [Fact]
    public void Parse_SemCabecalhoConhecido_DeveUsarPosicaoEAvisar()
    {
        var csv = "col1,col2,col3\n2026-06-01,Padaria,12.00";

        var resultado = CsvFaturaParser.Parse(csv);

        resultado.AvisoFormato.Should().NotBeNull();
        resultado.Itens.Should().ContainSingle(i => i.Descricao == "Padaria");
    }

    [Fact]
    public void Parse_ComMenosDeDuasLinhas_DeveRetornarAviso()
    {
        var resultado = CsvFaturaParser.Parse("apenas-cabecalho");

        resultado.Itens.Should().BeEmpty();
        resultado.AvisoFormato.Should().NotBeNull();
    }

    [Fact]
    public void Parse_ComMenosDeTresColunasSemCabecalho_DeveFalhar()
    {
        var csv = "a,b\nx,y";

        var resultado = CsvFaturaParser.Parse(csv);

        resultado.Itens.Should().BeEmpty();
        resultado.AvisoFormato.Should().Contain("colunas");
    }

    [Fact]
    public void GerarChave_DeveSerDeterministicaE16Hex()
    {
        var item = new CsvFaturaItem(new DateOnly(2026, 6, 1), "Mercado", 150.50m);

        var chave1 = CsvFaturaParser.GerarChave(item);
        var chave2 = CsvFaturaParser.GerarChave(item);

        chave1.Should().Be(chave2);
        chave1.Should().MatchRegex("^[0-9A-F]{16}$");
    }
}
