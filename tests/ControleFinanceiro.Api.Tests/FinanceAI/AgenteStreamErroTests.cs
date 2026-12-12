using System.Net.Http.Json;
using System.Text.Json;
using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Application.Common.Exceptions;
using ControleFinanceiro.Application.FinanceAI;
using ControleFinanceiro.Contracts.Agente;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace ControleFinanceiro.Api.Tests.FinanceAI;

/// <summary>
/// SEG-33: o evento de erro do chat por streaming não repassa a mensagem da
/// exceção (EF, HTTP, caminhos de arquivo) ao navegador.
/// </summary>
public sealed class AgenteStreamErroTests
{
    private const string DetalheInterno = "duplicate key value violates unique constraint \"IX_segredo\" em /app/App_Data";

    private sealed class AgenteQueFalha(Exception excecao) : IFinanceAgentService
    {
        public Task<AgentResponse> ProcessarAsync(AgentRequest request, CancellationToken cancellationToken) =>
            throw excecao;

        public Task<AgentResponse> ProcessarStreamAsync(
            AgentRequest request, Func<AgentStreamEvent, Task> onEvent, CancellationToken cancellationToken) =>
            throw excecao;
    }

    private static async Task<(string Corpo, string Mensagem)> PerguntarAsync(Exception excecao)
    {
        await using var factory = new CustomWebApplicationFactory(services =>
        {
            services.RemoveAll<IFinanceAgentService>();
            services.AddScoped<IFinanceAgentService>(_ => new AgenteQueFalha(excecao));
        });
        using var client = factory.CreateClient();

        using var resposta = await client.PostAsJsonAsync(
            "/api/v1/agente/perguntar-stream", new AgentePerguntarRequest("oi", null));
        var corpo = await resposta.Content.ReadAsStringAsync();

        var linha = corpo.Split('\n').Single(l => l.StartsWith("data: ", StringComparison.Ordinal));
        using var evento = JsonDocument.Parse(linha["data: ".Length..]);
        evento.RootElement.GetProperty("tipo").GetString().Should().Be("erro");
        return (corpo, evento.RootElement.GetProperty("dados").GetString()!);
    }

    [Fact]
    public async Task ErroInesperado_DevolveMensagemGenericaComReferencia()
    {
        var (corpo, mensagem) = await PerguntarAsync(new InvalidOperationException(DetalheInterno));

        corpo.Should().NotContain("IX_segredo").And.NotContain("App_Data").And.NotContain("duplicate key");
        mensagem.Should().StartWith("Não foi possível concluir a resposta. Tente novamente.");
        mensagem.Should().MatchRegex(@"\(ref: \S+\)$", "a referência permite achar o erro no log");
    }

    [Fact]
    public async Task ProvedorDeIaIndisponivel_MantemAMensagemPropriaSemDetalheDoProvedor()
    {
        var (corpo, mensagem) = await PerguntarAsync(new LlmUnavailableException(402, "insufficient balance (1008)"));

        corpo.Should().NotContain("insufficient balance").And.NotContain("1008");
        mensagem.Should().Be("O serviço de IA está indisponível no momento. Tente novamente mais tarde.");
    }
}
