using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Contracts.Agente;
using ControleFinanceiro.Contracts.Auth;
using ControleFinanceiro.Contracts.FinanceAI;
using ControleFinanceiro.Domain.FinanceAI;
using ControleFinanceiro.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ControleFinanceiro.Api.Tests.FinanceAI;

/// <summary>
/// Chave de escopo Worker criada por um membro (desde a chave vinculada à pessoa, o papel emitido é o
/// do dono e não mais "Agente"): continua operando a fila do Muse — e só ela.
/// </summary>
public sealed class MuseWorkerChaveDoMembroTests
{
    private const string CompletionJson =
        """{"text":"resposta do worker","toolCalls":[],"usage":{"inputTokens":1,"outputTokens":2},"stopReason":"end_turn"}""";

    private static async Task<ApiKeyCriadaResponse> CriarChaveWorkerAsync(HttpClient admin)
    {
        var resposta = await admin.PostAsJsonAsync("/api/v1/api-keys", new CriarApiKeyRequest("muse-worker", null, "Worker"));
        resposta.StatusCode.Should().Be(HttpStatusCode.Created, await resposta.Content.ReadAsStringAsync());
        return (await resposta.Content.ReadFromJsonAsync<ApiKeyCriadaResponse>())!;
    }

    [Fact]
    public async Task ChaveWorkerDoMembro_OperaAFila_ESoEla()
    {
        await using var host = await HostVariasFamilias.CriarAsync();
        var (admin, sessao) = await host.EntrarAsync("ana");
        var chave = await CriarChaveWorkerAsync(admin);
        chave.UsuarioId.Should().Be(sessao.Usuario.Id);
        using var worker = host.ClienteCom(chave.Key);

        (await worker.GetAsync("/api/v1/agente/muse/pendentes")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await worker.PostAsJsonAsync("/api/v1/agente/muse/responder",
                new ResponderMuseSolicitacaoRequest(Guid.NewGuid(), CompletionJson)))
            .StatusCode.Should().Be(HttpStatusCode.NotFound, "passa da autorização e só não acha a solicitação");

        // Nada além da fila: nem leitura, nem escrita, nem MCP, nem chat, nem gestão.
        (await worker.GetAsync("/api/v1/contas-pagar")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await worker.GetAsync("/api/v1/pessoas")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await worker.PostAsJsonAsync("/api/v1/pessoas", new { nome = "X" })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await worker.PostAsJsonAsync("/api/v1/mcp", new { jsonrpc = "2.0", id = 1, method = "tools/list" }))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await worker.PostAsJsonAsync("/api/v1/agente/perguntar", new AgentePerguntarRequest("oi")))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await worker.GetAsync("/api/v1/api-keys")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await worker.PutAsJsonAsync("/api/v1/llm/configuracao",
                new SalvarConfiguracaoLlmRequest("Muse", null, "f", "r", 1024, true, null, false)))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task PerguntaDoChatInterno_ApareceEmPendentes_EERespondidaAntesDeExpirar()
    {
        await using var host = await HostVariasFamilias.CriarAsync();
        var (admin, sessao) = await host.EntrarAsync("ana");
        (await admin.PutAsJsonAsync("/api/v1/llm/configuracao",
                new SalvarConfiguracaoLlmRequest("Muse", null, "muse-fast", "muse-reasoning", 1024, true, null, false)))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        var chave = await CriarChaveWorkerAsync(admin);
        using var worker = host.ClienteCom(chave.Key);

        var relogio = Stopwatch.StartNew();
        var pergunta = admin.PostAsJsonAsync("/api/v1/agente/perguntar", new AgentePerguntarRequest("Quanto gastei este mês?"));

        // Worker: lê a fila e responde, como o Muse faz em produção.
        MuseSolicitacaoPendenteResponse? pendente = null;
        while (pendente is null && relogio.Elapsed < TimeSpan.FromSeconds(60) && !pergunta.IsCompleted)
        {
            var resposta = await worker.GetAsync("/api/v1/agente/muse/pendentes");
            resposta.StatusCode.Should().Be(HttpStatusCode.OK, await resposta.Content.ReadAsStringAsync());
            pendente = (await resposta.Content.ReadFromJsonAsync<List<MuseSolicitacaoPendenteResponse>>())!.FirstOrDefault();
            if (pendente is null) await Task.Delay(200);
        }

        pendente.Should().NotBeNull("a pergunta do chat interno tem de aparecer na fila do worker");
        pendente!.FamiliaId.Should().Be(sessao.Usuario.Familia.Id);
        pendente.Messages.Should().Contain(m => m.Content.Contains("Quanto gastei este mês?"));
        (pendente.ExpiraEm - pendente.CriadaEm).Should().Be(TimeSpan.FromSeconds(120));

        (await worker.PostAsJsonAsync("/api/v1/agente/muse/responder",
                new ResponderMuseSolicitacaoRequest(pendente.Id, CompletionJson)))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        var respostaChat = await pergunta;
        relogio.Stop();
        respostaChat.StatusCode.Should().Be(HttpStatusCode.OK, await respostaChat.Content.ReadAsStringAsync());
        (await respostaChat.Content.ReadFromJsonAsync<AgentePerguntarResponse>())!.Resposta.Should().Contain("resposta do worker");
        relogio.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(120));

        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var gravada = await db.MuseLlmSolicitacoes.IgnoreQueryFilters().SingleAsync(s => s.Id == pendente.Id);
        gravada.Status.Should().Be(StatusMuseSolicitacao.Respondida);
        gravada.RespondidaEm.Should().BeBefore(gravada.ExpiraEm);
    }
}
