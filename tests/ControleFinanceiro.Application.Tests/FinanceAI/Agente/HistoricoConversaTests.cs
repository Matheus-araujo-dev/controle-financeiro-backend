using ControleFinanceiro.Application.FinanceAI;
using ControleFinanceiro.Application.FinanceAI.Agente;
using ControleFinanceiro.Domain.FinanceAI;
using FluentAssertions;

namespace ControleFinanceiro.Application.Tests.FinanceAI.Agente;

public sealed class HistoricoConversaTests
{
    private static readonly Guid ConversaId = Guid.NewGuid();
    private static readonly DateTime Base = new(2026, 12, 11, 12, 0, 0, DateTimeKind.Utc);

    private static AiMensagem Mensagem(string papel, string conteudo, int minuto)
    {
        var mensagem = AiMensagem.Criar(ConversaId, papel, conteudo);
        mensagem.StampCreation(Base.AddMinutes(minuto), null);
        return mensagem;
    }

    private static AiToolCall Chamada(string nome, int minuto, int ordem, string status = "ok", string saida = """{"ok":true}""")
    {
        var chamada = AiToolCall.Criar(ConversaId, nome, """{"a":1}""", saida, status, 1, 1,
            Guid.CreateVersion7(new DateTimeOffset(Base.AddMinutes(minuto)).AddMilliseconds(ordem)));
        chamada.StampCreation(Base.AddMinutes(minuto), null);
        return chamada;
    }

    [Fact]
    public void Montar_SemMensagens_DeveRetornarVazio()
    {
        HistoricoConversa.Montar([], []).Should().BeEmpty();
        HistoricoConversa.InicioTurnosComFerramentas([]).Should().BeNull();
    }

    [Fact]
    public void Montar_DeveIntercalarChamadasDeFerramentaDoTurnoNaOrdem()
    {
        var mensagens = new[]
        {
            Mensagem("assistant", "Resposta 1", 1),
            Mensagem("user", "Pergunta 1", 1)
        };
        var chamadas = new[]
        {
            Chamada("segunda", 1, 2, status: "erro"),
            Chamada("primeira", 1, 1)
        };

        var historico = HistoricoConversa.Montar(mensagens, chamadas);

        historico.Select(m => m.Role).Should().Equal(
            LlmRole.User, LlmRole.Assistant, LlmRole.ToolResult, LlmRole.Assistant, LlmRole.ToolResult, LlmRole.Assistant);
        historico[1].ToolCalls![0].ToolName.Should().Be("primeira");
        historico[1].ToolCalls![0].InputJson.Should().Be("""{"a":1}""");
        historico[2].ToolUseId.Should().Be(historico[1].ToolCalls![0].ToolUseId);
        historico[2].IsError.Should().BeFalse();
        historico[3].ToolCalls![0].ToolName.Should().Be("segunda");
        historico[4].IsError.Should().BeTrue();
        historico[5].Content.Should().Be("Resposta 1");
    }

    [Fact]
    public void Montar_SoReenviaFerramentasDosUltimosTurnos()
    {
        var mensagens = new List<AiMensagem>();
        var chamadas = new List<AiToolCall>();
        for (var turno = 0; turno < 5; turno++)
        {
            mensagens.Add(Mensagem("user", $"P{turno}", turno));
            mensagens.Add(Mensagem("assistant", $"R{turno}", turno));
            chamadas.Add(Chamada($"ferramenta_{turno}", turno, 0));
        }

        var historico = HistoricoConversa.Montar(mensagens, chamadas);

        historico.Where(m => m.ToolCalls is not null).Select(m => m.ToolCalls![0].ToolName)
            .Should().Equal("ferramenta_2", "ferramenta_3", "ferramenta_4");
        HistoricoConversa.InicioTurnosComFerramentas(mensagens).Should().Be(Base.AddMinutes(2));
    }

    [Fact]
    public void Montar_DeveLimitarMensagensEComecarPeloUsuario()
    {
        var mensagens = new List<AiMensagem>();
        for (var i = 0; i < 40; i++)
            mensagens.Add(Mensagem(i % 2 == 0 ? "user" : "assistant", $"m{i}", i));
        mensagens.Add(Mensagem("system", "ignorada", 99));
        mensagens.Add(Mensagem("user", "   ", 100));

        var historico = HistoricoConversa.Montar(mensagens, []);

        historico.Should().HaveCount(HistoricoConversa.MaximoMensagens);
        historico[0].Role.Should().Be(LlmRole.User);
        historico[^1].Content.Should().Be("m39");
    }

    [Fact]
    public void Montar_DeveJuntarMensagensConsecutivasDoMesmoPapel()
    {
        var mensagens = new[]
        {
            Mensagem("assistant", "órfã inicial", 0),
            Mensagem("user", "a", 1),
            Mensagem("user", "b", 2),
            Mensagem("assistant", "c", 3),
            Mensagem("assistant", "d", 4)
        };

        var historico = HistoricoConversa.Montar(mensagens, []);

        historico.Should().HaveCount(2);
        historico[0].Content.Should().Be("a\n\nb");
        historico[1].Content.Should().Be("c\n\nd");
    }

    [Fact]
    public void Montar_EntradaInvalidaDeFerramenta_DeveVirarObjetoVazio()
    {
        var chamada = AiToolCall.Criar(ConversaId, "x", "não é json", "saida", "ok", 0, 0);
        chamada.StampCreation(Base, null);

        var historico = HistoricoConversa.Montar([Mensagem("user", "p", 0), Mensagem("assistant", "r", 0)], [chamada]);

        historico[1].ToolCalls![0].InputJson.Should().Be("{}");
    }

    [Fact]
    public void Truncar_DeveCortarResultadosLongos()
    {
        HistoricoConversa.Truncar("curto").Should().Be("curto");

        var truncado = HistoricoConversa.Truncar(new string('x', 50), 10);
        truncado.Should().StartWith(new string('x', 10)).And.Contain("40 caracteres omitidos");
    }

    // LOG-28: o vínculo com o turno é a mensagem do assistente, não a igualdade de horário.
    [Fact]
    public void Montar_ChamadaComMensagemId_EntraNoTurnoMesmoComHorarioDiferente()
    {
        var pergunta = Mensagem("user", "Pergunta", 1);
        var resposta = Mensagem("assistant", "Resposta", 1);
        var chamada = AiToolCall.Criar(ConversaId, "consultar", """{"a":1}""", """{"ok":true}""", "ok", 1, 1,
            Guid.CreateVersion7(), mensagemId: resposta.Id);
        chamada.StampCreation(Base.AddMinutes(1).AddSeconds(3), null);

        var historico = HistoricoConversa.Montar([pergunta, resposta], [chamada]);

        historico.Select(m => m.Role).Should().Equal(LlmRole.User, LlmRole.Assistant, LlmRole.ToolResult, LlmRole.Assistant);
        historico[1].ToolCalls![0].ToolName.Should().Be("consultar");
    }
}
