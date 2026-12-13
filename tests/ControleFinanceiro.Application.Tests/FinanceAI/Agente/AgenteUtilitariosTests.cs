using System.Text.Json;
using System.Text.Json.Nodes;
using ControleFinanceiro.Application.FinanceAI.Agente;
using ControleFinanceiro.Application.FinanceAI.Agente.Operacoes;
using ControleFinanceiro.Application.FinanceAI.Agente.Referencias;
using ControleFinanceiro.SharedKernel.Abstractions;
using FluentAssertions;

namespace ControleFinanceiro.Application.Tests.FinanceAI.Agente;

public sealed class CorrespondenciaTextoTests
{
    [Theory]
    [InlineData("  Água  & Luz!! ", "agua luz")]
    [InlineData("CARTÃO-Nubank", "cartao nubank")]
    [InlineData(null, "")]
    [InlineData("   ", "")]
    public void Normalizar_DeveRemoverAcentosCaixaEPontuacao(string? entrada, string esperado) =>
        CorrespondenciaTexto.Normalizar(entrada).Should().Be(esperado);

    [Fact]
    public void Pontuar_DeveSeguirAHierarquiaDeCorrespondencia()
    {
        CorrespondenciaTexto.Pontuar("Mercado", "mercado").Should().Be(1);
        CorrespondenciaTexto.Pontuar("nu bank", "Nubank").Should().Be(0.97);
        CorrespondenciaTexto.Pontuar("conta", "Conta Nubank").Should().Be(0.9);
        CorrespondenciaTexto.Pontuar("nubank", "Conta Nubank").Should().Be(0.86);
        CorrespondenciaTexto.Pontuar("ubank", "Conta Nubank").Should().Be(0.8);
        CorrespondenciaTexto.Pontuar("", "Nubank").Should().Be(0);
    }

    [Fact]
    public void Pontuar_DeveTolerarErroDeDigitacao()
    {
        CorrespondenciaTexto.Pontuar("Itau", "Itaú").Should().Be(1);
        CorrespondenciaTexto.Pontuar("Nubnak", "Nubank").Should().BeGreaterThan(0.6);
        CorrespondenciaTexto.Pontuar("padaria", "Nubank").Should().BeLessThan(0.45);
    }

    [Fact]
    public void Pontuar_NumeroDiferente_NuncaEhCorrespondenciaForte()
    {
        CorrespondenciaTexto.Pontuar("Fornecedor Fase 4", "Fornecedor Fase 3").Should().Be(CorrespondenciaTexto.LimiteNumeroDivergente);
        CorrespondenciaTexto.Pontuar("final 1234", "Visa final 5678").Should().BeLessThanOrEqualTo(CorrespondenciaTexto.LimiteNumeroDivergente);
        CorrespondenciaTexto.Pontuar("final 5678", "Visa final 5678").Should().Be(0.86);
    }

    [Fact]
    public void Similaridade_DeStringsVaziasDeveSerUm() =>
        CorrespondenciaTexto.Similaridade(string.Empty, string.Empty).Should().Be(1);
}

public sealed class AgenteJsonTests
{
    [Fact]
    public void Serializar_DeveUsarCamelCaseOmitirNulosEManterAcentos()
    {
        var json = AgenteJson.Serializar(new { NomeCompleto = "João", Valor = (string?)null, Origem = OrigemValor.UnicaOpcao });

        json.Should().Be("""{"nomeCompleto":"João","origem":"unicaOpcao"}""");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("texto livre")]
    [InlineData("[1,2]")]
    public void TentarObjeto_ComEntradaQueNaoEhObjeto_DeveRetornarNull(string? entrada) =>
        AgenteJson.TentarObjeto(entrada).Should().BeNull();

    [Theory]
    [InlineData("""{"erro":"x"}""", true)]
    [InlineData("""{"sucesso":false}""", true)]
    [InlineData("""{"sucesso":true}""", false)]
    [InlineData("""{"sucesso":"nao"}""", false)]
    [InlineData("texto", false)]
    public void IndicaFalha_DeveReconhecerErros(string saida, bool esperado) =>
        AgenteJson.IndicaFalha(saida).Should().Be(esperado);

    [Fact]
    public void ErroFerramenta_DeveTrazerCodigoCampoOpcoesEProximoPasso()
    {
        var json = ErroFerramenta.Criar(CodigoErroFerramenta.ReferenciaAmbigua, "Ambíguo", "cartao",
            [new OpcaoSugerida("1", "Nubank")], "Pergunte", [new PendenciaCampo("valor", "Qual?")]);

        var obj = JsonNode.Parse(json)!.AsObject();
        obj["sucesso"]!.GetValue<bool>().Should().BeFalse();
        obj["erro"]!.GetValue<string>().Should().Be("Ambíguo");
        obj["codigo"]!.GetValue<string>().Should().Be("REFERENCIA_AMBIGUA");
        obj["campo"]!.GetValue<string>().Should().Be("cartao");
        obj["opcoes"]!.AsArray().Should().HaveCount(1);
        obj["pendencias"]!.AsArray().Should().HaveCount(1);
        obj["proximoPasso"]!.GetValue<string>().Should().Be("Pergunte");
    }

    [Fact]
    public void ErroFerramenta_SemOpcoes_DeveOmitirCamposVazios()
    {
        var obj = JsonNode.Parse(ErroFerramenta.Criar(CodigoErroFerramenta.ErroInterno, "Falhou", opcoes: []))!.AsObject();

        obj.ContainsKey("opcoes").Should().BeFalse();
        obj.ContainsKey("campo").Should().BeFalse();
    }
}

public sealed class DadosOperacaoTests
{
    private static readonly DateOnly Hoje = new(2026, 12, 11);

    private static DadosOperacao Dados(string json) => new(JsonNode.Parse(json)!.AsObject(), Hoje);

    [Theory]
    [InlineData("""{"v":45.9}""", 45.9)]
    [InlineData("""{"v":"45,90"}""", 45.9)]
    [InlineData("""{"v":"R$ 1.234,56"}""", 1234.56)]
    [InlineData("""{"v":"1.234"}""", 1234)]
    [InlineData("""{"v":"12.5"}""", 12.5)]
    public void Decimal_DeveAceitarFormatosBrasileiros(string json, double esperado) =>
        Dados(json).Decimal("v").Should().Be((decimal)esperado);

    [Fact]
    public void Decimal_Invalido_DeveVirarPendencia()
    {
        var dados = Dados("""{"v":"muito"}""");

        dados.Decimal("v").Should().BeNull();
        dados.ErrosFormato.Should().ContainSingle(p => p.Campo == "v");
    }

    [Theory]
    [InlineData("""{"v":1e30}""")]
    [InlineData("""{"v":2000000000}""")]
    [InlineData("""{"v":"2.000.000.000,00"}""")]
    public void Decimal_ForaDaFaixa_DeveVirarPendencia(string json)
    {
        var dados = Dados(json);

        dados.Decimal("v").Should().BeNull();
        dados.ErrosFormato.Should().ContainSingle(p => p.Campo == "v");
    }

    [Fact]
    public void Decimal_ComEspacoNaoSeparavel_DeveSerAceito() =>
        Dados("{\"v\":\"R$\u00A01.234,56\"}").Decimal("v").Should().Be(1234.56m);

    [Fact]
    public void Decimal_Ausente_NaoGeraPendencia()
    {
        var dados = Dados("{}");

        dados.Decimal("v").Should().BeNull();
        dados.ErrosFormato.Should().BeEmpty();
        dados.Informado("v").Should().BeFalse();
    }

    [Theory]
    [InlineData("""{"n":3}""", 3)]
    [InlineData("""{"n":"10x"}""", 10)]
    [InlineData("""{"n":"2"}""", 2)]
    public void Inteiro_DeveAceitarNumeroOuTexto(string json, int esperado) =>
        Dados(json).Inteiro("n").Should().Be(esperado);

    [Fact]
    public void Inteiro_Invalido_DeveVirarPendencia()
    {
        var dados = Dados("""{"n":"duas"}""");

        dados.Inteiro("n").Should().BeNull();
        dados.ErrosFormato.Should().ContainSingle();
    }

    [Theory]
    [InlineData("""{"b":true}""", true)]
    [InlineData("""{"b":false}""", false)]
    [InlineData("""{"b":"Sim"}""", true)]
    [InlineData("""{"b":"não"}""", false)]
    [InlineData("""{"b":"já paguei"}""", true)]
    public void Booleano_DeveAceitarSimNao(string json, bool esperado) =>
        Dados(json).Booleano("b").Should().Be(esperado);

    [Fact]
    public void Booleano_Invalido_DeveVirarPendencia()
    {
        var dados = Dados("""{"b":"talvez"}""");

        dados.Booleano("b").Should().BeNull();
        dados.ErrosFormato.Should().ContainSingle();
    }

    [Theory]
    [InlineData("hoje", "2026-12-11")]
    [InlineData("Ontem", "2026-12-10")]
    [InlineData("anteontem", "2026-12-09")]
    [InlineData("amanhã", "2026-12-12")]
    [InlineData("2026-11-30", "2026-11-30")]
    [InlineData("05/01/2027", "2027-01-05")]
    [InlineData("5/1/27", "2027-01-05")]
    [InlineData("15/12", "2026-12-15")]
    [InlineData("03/04", "2026-04-03")]
    [InlineData("2026-11-30T23:30:00-03:00", "2026-11-30")]
    [InlineData("2026-11-30T10:00:00", "2026-11-30")]
    public void Data_DeveAceitarFormatosComuns(string texto, string esperado) =>
        Dados(JsonSerializer.Serialize(new { d = texto })).Data("d").Should().Be(DateOnly.Parse(esperado, System.Globalization.CultureInfo.InvariantCulture));

    [Fact]
    public void Data_Invalida_DeveVirarPendencia()
    {
        var dados = Dados("""{"d":"31/02"}""");

        dados.Data("d").Should().BeNull();
        dados.ErrosFormato.Should().ContainSingle(p => p.Campo == "d");
    }

    [Fact]
    public void Texto_DeveIgnorarNuloEVazioEConverterNumeros()
    {
        var dados = Dados("""{"a":null,"b":"  ","c":12,"d":" x "}""");

        dados.Texto("a").Should().BeNull();
        dados.Texto("b").Should().BeNull();
        dados.Texto("c").Should().Be("12");
        dados.Texto("d").Should().Be("x");
        dados.Hoje.Should().Be(Hoje);
    }

    [Fact]
    public void DataReferencia_DeveUsarFusoDeBrasilia()
    {
        var clock = new RelogioFixo(new DateTime(2026, 12, 12, 1, 30, 0, DateTimeKind.Utc));

        DataReferencia.Hoje(clock).Should().Be(new DateOnly(2026, 12, 11));
    }

    [Fact]
    public void Formato_DeveUsarPadraoBrasileiro()
    {
        Formato.Moeda(1234.5m).Should().Contain("1.234,50");
        Formato.Data(new DateOnly(2026, 1, 5)).Should().Be("05/01/2026");
        Formato.SimNao(true).Should().Be("sim");
        Formato.SimNao(false).Should().Be("não");
    }

    private sealed class RelogioFixo(DateTime utcNow) : SharedKernel.Abstractions.IClock
    {
        public DateTime UtcNow => utcNow;
    }
}

public sealed class LiquidarLancamentoRegrasTests
{
    [Theory]
    [InlineData("Curso de inglês 2/3", "curso de ingles")]
    [InlineData("Curso de inglês (10/12)", "curso de ingles")]
    [InlineData("Conta de luz", "conta de luz")]
    [InlineData("Visa final 4242", "visa final 4242")]
    public void ChaveSerie_DeveIgnorarSufixoDeParcela(string descricao, string esperado) =>
        LiquidarLancamentoOperacao.ChaveSerie(descricao).Should().Be(esperado);

    [Theory]
    [InlineData("Despesa", "pagar")]
    [InlineData("contas a pagar", "pagar")]
    [InlineData("Recebimento", "receber")]
    [InlineData("receita", "receber")]
    [InlineData("outro", null)]
    [InlineData(null, null)]
    public void NormalizarTipo_DeveAceitarSinonimos(string? tipo, string? esperado) =>
        LiquidarLancamentoOperacao.NormalizarTipo(tipo).Should().Be(esperado);
}
