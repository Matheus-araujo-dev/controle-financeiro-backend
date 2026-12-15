using System.Text.Json.Nodes;
using ControleFinanceiro.Application.FinanceAI.Agente;
using ControleFinanceiro.Application.FinanceAI.Tools;
using FluentAssertions;

namespace ControleFinanceiro.Application.Tests.FinanceAI.Agente;

/// <summary>Paridade MCP × telas: campo fora do schema (typo) é recusado, não ignorado.</summary>
public sealed class ValidadorEsquemaFerramentaTests
{
    private sealed class Ferramenta(string schema) : IFinanceTool
    {
        public string Name => "gerenciar_categoria";
        public string Description => "desc";
        public string InputSchema => schema;
        public Task<string> ExecuteAsync(string inputJson, ToolContext context, CancellationToken cancellationToken) =>
            Task.FromResult("{}");
    }

    private const string Schema = """
        {"type":"object","properties":{
          "nome":{"type":"string"},
          "valorEstimado":{"type":"number"},
          "itens":{"type":"array","items":{"type":"object","properties":{"valor":{"type":"number"}},"required":["valor"]}}
        },"required":["nome"]}
        """;

    private static JsonObject Entrada(string json) => JsonNode.Parse(json)!.AsObject();

    [Fact]
    public void CampoValido_EConfirmacao_Passam()
    {
        ValidadorEsquemaFerramenta.Validar(new Ferramenta(Schema),
            Entrada("""{"nome":"Pets","valorEstimado":"45,90","itens":[{"valor":10}],"confirmacao":"cf-x"}"""))
            .Should().BeNull();
    }

    [Fact]
    public void Typo_EhRecusadoComSugestaoDoCampoCerto()
    {
        var erro = JsonNode.Parse(ValidadorEsquemaFerramenta.Validar(new Ferramenta(Schema),
            Entrada("""{"nome":"Pets","valorEstimaddo":100}"""))!)!.AsObject();

        erro["codigo"]!.GetValue<string>().Should().Be(CodigoErroFerramenta.EntradaInvalida);
        erro["campo"]!.GetValue<string>().Should().Be("valorEstimaddo");
        erro["erro"]!.GetValue<string>().Should().Contain("valorEstimado");
        erro["opcoes"]![0]!["valor"]!.GetValue<string>().Should().Be("valorEstimado");
    }

    [Fact]
    public void CampoDesconhecidoSemParecido_ListaOsAceitos()
    {
        var erro = JsonNode.Parse(ValidadorEsquemaFerramenta.Validar(new Ferramenta(Schema),
            Entrada("""{"nome":"Pets","xyz":1}"""))!)!.AsObject();

        erro["erro"]!.GetValue<string>().Should().Contain("nome").And.Contain("valorEstimado");
    }

    [Fact]
    public void TypoAninhado_EhRecusadoComCaminho()
    {
        var erro = JsonNode.Parse(ValidadorEsquemaFerramenta.Validar(new Ferramenta(Schema),
            Entrada("""{"nome":"Pets","itens":[{"vallor":10}]}"""))!)!.AsObject();

        erro["campo"]!.GetValue<string>().Should().Be("itens[0].vallor");
        erro["erro"]!.GetValue<string>().Should().Contain("'valor'");
    }

    [Theory]
    [InlineData("""{"nome":"Pets","itens":{"valor":10}}""", "itens")]
    [InlineData("""{"nome":{"a":1}}""", "nome")]
    [InlineData("""{"nome":"Pets","itens":[10]}""", "itens[0]")]
    public void FormatoConteinerErrado_EhRecusado(string entrada, string campo)
    {
        var erro = JsonNode.Parse(ValidadorEsquemaFerramenta.Validar(new Ferramenta(Schema), Entrada(entrada))!)!.AsObject();

        erro["codigo"]!.GetValue<string>().Should().Be(CodigoErroFerramenta.EntradaInvalida);
        erro["campo"]!.GetValue<string>().Should().Be(campo);
    }

    [Fact]
    public void Null_NaoEhRecusado_LimparCampoAnulavelContinuaValendo()
    {
        ValidadorEsquemaFerramenta.Validar(new Ferramenta(Schema),
            Entrada("""{"nome":null,"valorEstimado":null,"itens":null}""")).Should().BeNull();
    }

    [Fact]
    public void SchemaSemPropriedades_NaoValida_FerramentaLegada()
    {
        ValidadorEsquemaFerramenta.Validar(new Ferramenta("{}"), Entrada("""{"qualquer":1}""")).Should().BeNull();
    }

    [Fact]
    public void SchemaEnviado_FechaObjetosComAdditionalProperties()
    {
        var schema = JsonNode.Parse(ConfirmacaoEscrita.Schema(new Ferramenta(Schema)))!.AsObject();

        schema["additionalProperties"]!.GetValue<bool>().Should().BeFalse();
        schema["properties"]!["itens"]!["items"]!["additionalProperties"]!.GetValue<bool>().Should().BeFalse();
        schema["properties"]![ConfirmacaoEscrita.CampoConfirmacao].Should().NotBeNull();
    }
}
