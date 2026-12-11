using System.Text.Json.Nodes;
using ControleFinanceiro.Application.FinanceAI;
using ControleFinanceiro.Infrastructure.FinanceAI;
using FluentAssertions;

namespace ControleFinanceiro.Infrastructure.Tests.FinanceAI;

public sealed class LlmMensagensFormatterTests
{
    private static readonly IReadOnlyList<LlmMessage> TrocaComFerramentas =
    [
        new LlmMessage(LlmRole.User, "quanto gastei?") { ImageBase64 = "AAA=", ImageMimeType = "image/png" },
        new LlmMessage(LlmRole.Assistant, "Vou consultar.")
        {
            ToolCalls =
            [
                new LlmToolCall("buscar_saldo", """{"conta":"Itaú"}""", "t1"),
                new LlmToolCall("buscar_resumo", "não-json", "t2")
            ]
        },
        new LlmMessage(LlmRole.ToolResult, """{"saldo":10}""") { ToolUseId = "t1" },
        new LlmMessage(LlmRole.ToolResult, "") { ToolUseId = "t2", IsError = true },
        new LlmMessage(LlmRole.Assistant, "Saldo: R$ 10,00"),
        new LlmMessage(LlmRole.User, "obrigado")
    ];

    [Fact]
    public void ParaAnthropic_DeveGerarBlocosNativosEAgruparPapeisConsecutivos()
    {
        var mensagens = LlmMensagensFormatter.ParaAnthropic(TrocaComFerramentas);

        mensagens.Select(m => m!["role"]!.GetValue<string>()).Should().Equal("user", "assistant", "user", "assistant", "user");

        var usuario = mensagens[0]!["content"]!.AsArray();
        usuario[0]!["type"]!.GetValue<string>().Should().Be("image");
        usuario[0]!["source"]!["media_type"]!.GetValue<string>().Should().Be("image/png");
        usuario[1]!["text"]!.GetValue<string>().Should().Be("quanto gastei?");

        var assistente = mensagens[1]!["content"]!.AsArray();
        assistente.Select(b => b!["type"]!.GetValue<string>()).Should().Equal("text", "tool_use", "tool_use");
        assistente[1]!["input"]!["conta"]!.GetValue<string>().Should().Be("Itaú");
        assistente[2]!["input"]!.AsObject().Count.Should().Be(0);

        var resultados = mensagens[2]!["content"]!.AsArray();
        resultados.Should().HaveCount(2);
        resultados[0]!["tool_use_id"]!.GetValue<string>().Should().Be("t1");
        resultados[1]!["is_error"]!.GetValue<bool>().Should().BeTrue();
        resultados[1]!["content"]!.GetValue<string>().Should().Be("(vazio)");
    }

    [Fact]
    public void ParaAnthropic_AssistenteSemTextoNemFerramentas_DeveSerOmitido()
    {
        var mensagens = LlmMensagensFormatter.ParaAnthropic(
        [
            new LlmMessage(LlmRole.User, "a"),
            new LlmMessage(LlmRole.Assistant, "  ")
        ]);

        mensagens.Should().ContainSingle();
    }

    [Fact]
    public void ParaOpenAi_DeveGerarToolCallsERoleTool()
    {
        var mensagens = LlmMensagensFormatter.ParaOpenAi("sistema", TrocaComFerramentas);

        mensagens.Select(m => m!["role"]!.GetValue<string>()).Should().Equal("system", "user", "assistant", "tool", "tool", "assistant", "user");
        mensagens[0]!["content"]!.GetValue<string>().Should().Be("sistema");
        mensagens[1]!["content"]![0]!["image_url"]!["url"]!.GetValue<string>().Should().Be("data:image/png;base64,AAA=");

        var chamadas = mensagens[2]!["tool_calls"]!.AsArray();
        chamadas.Should().HaveCount(2);
        chamadas[0]!["function"]!["arguments"]!.GetValue<string>().Should().Be("""{"conta":"Itaú"}""");
        chamadas[1]!["function"]!["arguments"]!.GetValue<string>().Should().Be("{}");
        mensagens[3]!["tool_call_id"]!.GetValue<string>().Should().Be("t1");
        mensagens[6]!["content"]!.GetValue<string>().Should().Be("obrigado");
    }

    [Fact]
    public void ParaOpenAi_AssistenteComFerramentasSemTexto_DeveTerContentNulo()
    {
        var mensagens = LlmMensagensFormatter.ParaOpenAi("s",
        [
            new LlmMessage(LlmRole.Assistant, string.Empty) { ToolCalls = [new LlmToolCall("x", "{}", "1")] }
        ]);

        mensagens[1]!.AsObject().ContainsKey("content").Should().BeTrue();
        mensagens[1]!["content"].Should().BeNull();
    }

    [Fact]
    public void ParaTexto_DeveRenderizarChamadasEResultados()
    {
        LlmMensagensFormatter.ParaTexto(TrocaComFerramentas[1])
            .Should().Contain("Vou consultar.").And.Contain("[chamada de ferramenta buscar_saldo id=t1]").And.Contain("Itaú");
        LlmMensagensFormatter.ParaTexto(TrocaComFerramentas[3]).Should().StartWith("[resultado da ferramenta id=t2 (erro)]");
        LlmMensagensFormatter.ParaTexto(TrocaComFerramentas[2]).Should().Be("""[resultado da ferramenta id=t1] {"saldo":10}""");
        LlmMensagensFormatter.ParaTexto(TrocaComFerramentas[5]).Should().Be("obrigado");
    }

    [Fact]
    public void TextoAnthropic_DeveConcatenarBlocosDeTexto()
    {
        var blocos = JsonNode.Parse("""[{"type":"text","text":"a"},{"type":"tool_use"},{"type":"text","text":"b"}]""")!.AsArray();

        LlmMensagensFormatter.TextoAnthropic(blocos).Should().Be("a\nb");
        LlmMensagensFormatter.TextoAnthropic(new JsonArray()).Should().BeNull();
    }
}
