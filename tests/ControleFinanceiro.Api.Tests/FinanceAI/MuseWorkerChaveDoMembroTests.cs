using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using ControleFinanceiro.Api.Controllers;
using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Contracts.Agente;
using ControleFinanceiro.Contracts.Auth;
using ControleFinanceiro.Contracts.FinanceAI;
using ControleFinanceiro.Domain.FinanceAI;
using ControleFinanceiro.Domain.Identidade;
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

    private const string Pendentes = "/api/v1/agente/muse/pendentes";
    private const string Responder = "/api/v1/agente/muse/responder";

    private static Task<ApiKeyCriadaResponse> CriarChaveWorkerAsync(HttpClient admin) =>
        CriarChaveAsync(admin, "muse-worker", "Worker");

    private static async Task<ApiKeyCriadaResponse> CriarChaveAsync(HttpClient cliente, string nome, string escopo)
    {
        var resposta = await cliente.PostAsJsonAsync("/api/v1/api-keys", new CriarApiKeyRequest(nome, null, escopo));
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

    private static async Task<(HttpStatusCode Pendentes, HttpStatusCode Responder)> UsarFilaAsync(HttpClient cliente) =>
        ((await cliente.GetAsync(Pendentes)).StatusCode,
         (await cliente.PostAsJsonAsync(Responder, new ResponderMuseSolicitacaoRequest(Guid.NewGuid(), CompletionJson))).StatusCode);

    [Theory]
    [InlineData("Leitura")]
    [InlineData("Escrita")]
    public async Task ChaveSemEscopoWorker_Recebe403NaFila(string escopo)
    {
        await using var host = await HostVariasFamilias.CriarAsync();
        var (admin, _) = await host.EntrarAsync("ana");
        var chave = await CriarChaveAsync(admin, "muse-worker", escopo);
        using var cliente = host.ClienteCom(chave.Key);

        (await UsarFilaAsync(cliente)).Should().Be((HttpStatusCode.Forbidden, HttpStatusCode.Forbidden));
    }

    [Fact]
    public async Task ChaveWorker_TentandoEscrever_ERecusada()
    {
        await using var host = await HostVariasFamilias.CriarAsync();
        var (admin, _) = await host.EntrarAsync("ana");
        var chave = await CriarChaveWorkerAsync(admin);
        using var worker = host.ClienteCom(chave.Key);

        (await worker.PostAsJsonAsync("/api/v1/pessoas", new { nome = "X" })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await worker.PostAsJsonAsync("/api/v1/contas-pagar", new { descricao = "X", valor = 1 })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await worker.PostAsJsonAsync("/api/v1/api-keys", new CriarApiKeyRequest("outra", null, "Escrita")))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await worker.DeleteAsync($"/api/v1/api-keys/{chave.Id}")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await worker.PostAsJsonAsync("/api/v1/mcp", new
            {
                jsonrpc = "2.0", id = 1, method = "tools/call",
                @params = new { name = "gerenciar_pessoa", arguments = new { acao = "criar", nome = "X" } },
            }))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task ChaveWorkerRevogada_NaoOperaAFila()
    {
        await using var host = await HostVariasFamilias.CriarAsync();
        var (admin, _) = await host.EntrarAsync("ana");
        var chave = await CriarChaveWorkerAsync(admin);
        (await admin.DeleteAsync($"/api/v1/api-keys/{chave.Id}")).IsSuccessStatusCode.Should().BeTrue();
        using var worker = host.ClienteCom(chave.Key);

        var (pendentes, responder) = await UsarFilaAsync(worker);
        pendentes.Should().BeOneOf(HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden);
        responder.Should().BeOneOf(HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task ChaveWorkerExpirada_NaoOperaAFila()
    {
        await using var host = await HostVariasFamilias.CriarAsync();
        var (admin, _) = await host.EntrarAsync("ana");
        var chave = await CriarChaveWorkerAsync(admin);
        using (var scope = host.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await db.ApiKeys.IgnoreQueryFilters().Where(k => k.Id == chave.Id)
                .ExecuteUpdateAsync(u => u.SetProperty(k => k.ExpiraEmUtc, DateTime.UtcNow.AddMinutes(-1)));
        }
        using var worker = host.ClienteCom(chave.Key);

        var (pendentes, responder) = await UsarFilaAsync(worker);
        pendentes.Should().BeOneOf(HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden);
        responder.Should().BeOneOf(HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task ChaveWorkerDeDonoMembro_OperaAFila()
    {
        await using var host = await HostVariasFamilias.CriarAsync();
        var (admin, sessao) = await host.EntrarAsync("ana");
        var familiaId = sessao.Usuario.Familia.Id;
        var (_, sessaoMembro) = await host.EntrarNaFamiliaAsync(admin, familiaId, "bia", "Membro");
        // Só administrador emite chave pela tela/API; a chave do Membro é semeada como as antigas
        // emitidas antes dessa regra, ligada a ele e com escopo Worker.
        var raw = "cfk_" + Convert.ToBase64String(RandomNumberGenerator.GetBytes(48)).Replace('+', '-').Replace('/', '_').TrimEnd('=');
        using (var scope = host.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.DefinirWorkspaceCorrente(familiaId);
            db.ApiKeys.Add(ApiKey.Criar("muse-worker", Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw))),
                raw[..8], familiaId, nameof(PapelFamilia.Membro), escopo: EscopoApiKey.Worker, usuarioId: sessaoMembro.Usuario.Id));
            await db.SaveChangesAsync();
        }
        using var worker = host.ClienteCom(raw);

        var pendentes = await worker.GetAsync(Pendentes);
        pendentes.StatusCode.Should().Be(HttpStatusCode.OK, await pendentes.Content.ReadAsStringAsync());
        (await UsarFilaAsync(worker)).Responder.Should().Be(HttpStatusCode.NotFound, "passa da autorização e só não acha a solicitação");
    }

    [Fact]
    public async Task PrefixoConfigurado_ValeTambemParaChaveWorker()
    {
        await using var host = await HostVariasFamilias.CriarAsync(configuracoes: new Dictionary<string, string>
        {
            [MuseLlmController.ChavePrefixoNomeWorker] = "muse-",
        });
        var (admin, _) = await host.EntrarAsync("ana");
        var comPrefixo = await CriarChaveAsync(admin, "muse-worker", "Worker");
        var semPrefixo = await CriarChaveAsync(admin, "outro-worker", "Worker");
        using var workerOk = host.ClienteCom(comPrefixo.Key);
        using var workerFora = host.ClienteCom(semPrefixo.Key);

        (await UsarFilaAsync(workerOk)).Should().Be((HttpStatusCode.OK, HttpStatusCode.NotFound));
        (await UsarFilaAsync(workerFora)).Should().Be((HttpStatusCode.Forbidden, HttpStatusCode.Forbidden));
    }
}
