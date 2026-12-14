using Microsoft.EntityFrameworkCore;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using ControleFinanceiro.Api.Configuration;
using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Application.FinanceAI;
using ControleFinanceiro.Contracts.Auth;
using ControleFinanceiro.Contracts.FinanceAI;
using ControleFinanceiro.Domain.FinanceAI;
using ControleFinanceiro.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace ControleFinanceiro.Api.Tests.FinanceAI;

/// <summary>
/// Testa a fila do worker Muse: GET /api/v1/agente/muse/pendentes e
/// POST /api/v1/agente/muse/responder via HTTP real.
/// </summary>
public sealed class MuseLlmControllerTests(CustomWebApplicationFactory factory)
    : IClassFixture<CustomWebApplicationFactory>
{
    private readonly CustomWebApplicationFactory _factory = factory;

    private const string CompletionJsonValido =
        """{"text":"resposta do worker","toolCalls":[],"usage":{"inputTokens":1,"outputTokens":2},"stopReason":"end_turn"}""";

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private Guid FamiliaDev =>
        _factory.Services.GetRequiredService<IOptions<AuthOptions>>().Value.DevelopmentFamiliaId;

    private async Task<string> CriarChaveAgenteAsync(string escopo = "Worker")
    {
        using var adminClient = _factory.CreateClient();
        var response = await adminClient.PostAsJsonAsync("/api/v1/api-keys", new CriarApiKeyRequest("Worker Muse Teste", null, escopo));

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        var created = await response.Content.ReadFromJsonAsync<ApiKeyCriadaResponse>();
        return created!.Key;
    }

    [Theory]
    [InlineData("Escrita")]
    [InlineData("Leitura")]
    public async Task ListarPendentes_ComChaveSemEscopoWorker_Retorna403(string escopo)
    {
        using var client = CriarClienteComApiKey(await CriarChaveAgenteAsync(escopo));

        var resposta = await client.GetAsync("/api/v1/agente/muse/pendentes");

        resposta.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task ChaveWorker_SoAlcancaAFila_NaoLeDadosDaFamilia()
    {
        using var client = CriarClienteComApiKey(await CriarChaveAgenteAsync());

        (await client.GetAsync("/api/v1/agente/muse/pendentes")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.GetAsync("/api/v1/contas-pagar")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await client.GetAsync("/api/v1/pessoas")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task ChaveAnteriorAoEscopo_Legado_ContinuaOperandoAFila()
    {
        var rawKey = await CriarChaveAgenteAsync("Escrita");
        await using (var scope = _factory.Services.CreateWorkspaceAsyncScope())
        {
            // Como a migration deixa as chaves que já existiam.
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await db.Database.ExecuteSqlRawAsync("UPDATE api_keys SET \"Escopo\" = 'Legado' WHERE \"KeyPrefix\" = {0}", rawKey[..8]);
        }

        using var client = CriarClienteComApiKey(rawKey);

        (await client.GetAsync("/api/v1/agente/muse/pendentes")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.GetAsync("/api/v1/contas-pagar")).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    private HttpClient CriarClienteComApiKey(string rawKey)
    {
        var client = _factory.CreateAnonymousClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", rawKey);
        return client;
    }

    private async Task<Guid> SemearPendenteAsync(Guid familiaId, DateTime expiraEm)
    {
        await using var scope = _factory.Services.CreateWorkspaceAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var requestJson = JsonSerializer.Serialize(
            new LlmRequest(LlmModelTier.Fast, "system teste", [new LlmMessage(LlmRole.User, "olá")]),
            JsonOpts);
        var solicitacao = MuseLlmSolicitacao.Criar(familiaId, requestJson, DateTime.UtcNow, expiraEm);
        // A gravação precisa sair no workspace da própria solicitação (SEG-30).
        db.DefinirWorkspaceCorrente(familiaId);
        db.MuseLlmSolicitacoes.Add(solicitacao);
        await db.SaveChangesAsync();
        return solicitacao.Id;
    }

    [Fact]
    public async Task ListarPendentes_ComApiKeyAgente_DeveRetornarSomenteNaoExpiradas()
    {
        await _factory.ResetDatabaseAsync();
        var familiaId = FamiliaDev;
        var id = await SemearPendenteAsync(familiaId, DateTime.UtcNow.AddMinutes(10));
        await SemearPendenteAsync(familiaId, DateTime.UtcNow.AddMinutes(-5));
        var rawKey = await CriarChaveAgenteAsync();
        using var client = CriarClienteComApiKey(rawKey);

        var pendentes = await client.GetFromJsonAsync<List<MuseSolicitacaoPendenteResponse>>("/api/v1/agente/muse/pendentes");

        pendentes.Should().ContainSingle();
        pendentes![0].Id.Should().Be(id);
        pendentes[0].FamiliaId.Should().Be(familiaId);
        pendentes[0].Tier.Should().Be("Fast");
        pendentes[0].SystemPrompt.Should().Be("system teste");
        pendentes[0].Messages.Should().ContainSingle().Which.Content.Should().Be("olá");
        pendentes[0].Tools.Should().BeNull();
    }

    [Fact]
    public async Task ListarPendentes_DeveLimitarAsDezMaisAntigas()
    {
        await _factory.ResetDatabaseAsync();
        var ids = new List<Guid>();
        for (var i = 0; i < 12; i++)
            ids.Add(await SemearPendenteAsync(FamiliaDev, DateTime.UtcNow.AddMinutes(10)));
        var rawKey = await CriarChaveAgenteAsync();
        using var client = CriarClienteComApiKey(rawKey);

        var pendentes = await client.GetFromJsonAsync<List<MuseSolicitacaoPendenteResponse>>("/api/v1/agente/muse/pendentes");

        pendentes.Should().HaveCount(10);
        pendentes!.Select(p => p.Id).Should().BeEquivalentTo(ids.Take(10));
    }

    [Fact]
    public async Task Responder_CompletionJsonAcimaDoLimite_DeveRetornar400()
    {
        await _factory.ResetDatabaseAsync();
        var id = await SemearPendenteAsync(FamiliaDev, DateTime.UtcNow.AddMinutes(10));
        var rawKey = await CriarChaveAgenteAsync();
        using var client = CriarClienteComApiKey(rawKey);
        var texto = new string('a', ResponderMuseSolicitacaoRequest.TamanhoMaximoCompletionJson);
        var completion = $$"""{"text":"{{texto}}","toolCalls":[],"usage":{"inputTokens":1,"outputTokens":2},"stopReason":"end_turn"}""";

        var response = await client.PostAsJsonAsync(
            "/api/v1/agente/muse/responder",
            new ResponderMuseSolicitacaoRequest(id, completion));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task ListarPendentes_ComJwt_DeveRetornar403()
    {
        await _factory.ResetDatabaseAsync();
        await SemearPendenteAsync(FamiliaDev, DateTime.UtcNow.AddMinutes(10));
        using var client = _factory.CreateClient();

        var response = await client.GetAsync("/api/v1/agente/muse/pendentes");

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task ListarPendentes_SemAutenticacao_DeveRetornar401()
    {
        using var client = _factory.CreateAnonymousClient();

        var response = await client.GetAsync("/api/v1/agente/muse/pendentes");

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Responder_ComCompletionValido_DeveMarcarRespondida()
    {
        await _factory.ResetDatabaseAsync();
        var id = await SemearPendenteAsync(FamiliaDev, DateTime.UtcNow.AddMinutes(10));
        var rawKey = await CriarChaveAgenteAsync();
        using var client = CriarClienteComApiKey(rawKey);

        var response = await client.PostAsJsonAsync(
            "/api/v1/agente/muse/responder",
            new ResponderMuseSolicitacaoRequest(id, CompletionJsonValido));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await response.Content.ReadFromJsonAsync<MuseSolicitacaoRespostaResponse>();
        body!.SolicitacaoId.Should().Be(id);
        body.Status.Should().Be("Respondida");
        body.RespondidaEm.Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromMinutes(1));

        var pendentes = await client.GetFromJsonAsync<List<MuseSolicitacaoPendenteResponse>>("/api/v1/agente/muse/pendentes");
        pendentes.Should().BeEmpty();
    }

    [Fact]
    public async Task Responder_DuasVezes_DeveRetornar409NaSegunda()
    {
        await _factory.ResetDatabaseAsync();
        var id = await SemearPendenteAsync(FamiliaDev, DateTime.UtcNow.AddMinutes(10));
        var rawKey = await CriarChaveAgenteAsync();
        using var client = CriarClienteComApiKey(rawKey);
        var request = new ResponderMuseSolicitacaoRequest(id, CompletionJsonValido);

        var primeira = await client.PostAsJsonAsync("/api/v1/agente/muse/responder", request);
        primeira.StatusCode.Should().Be(HttpStatusCode.OK);

        var segunda = await client.PostAsJsonAsync("/api/v1/agente/muse/responder", request);
        segunda.StatusCode.Should().Be(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Responder_IdInexistente_DeveRetornar404()
    {
        await _factory.ResetDatabaseAsync();
        var rawKey = await CriarChaveAgenteAsync();
        using var client = CriarClienteComApiKey(rawKey);

        var response = await client.PostAsJsonAsync(
            "/api/v1/agente/muse/responder",
            new ResponderMuseSolicitacaoRequest(Guid.NewGuid(), CompletionJsonValido));

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Responder_SolicitacaoDeOutraFamilia_DeveRetornar404()
    {
        await _factory.ResetDatabaseAsync();
        var id = await SemearPendenteAsync(Guid.NewGuid(), DateTime.UtcNow.AddMinutes(10));
        var rawKey = await CriarChaveAgenteAsync();
        using var client = CriarClienteComApiKey(rawKey);

        var response = await client.PostAsJsonAsync(
            "/api/v1/agente/muse/responder",
            new ResponderMuseSolicitacaoRequest(id, CompletionJsonValido));

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Responder_CompletionJsonInvalido_DeveRetornar400()
    {
        await _factory.ResetDatabaseAsync();
        var id = await SemearPendenteAsync(FamiliaDev, DateTime.UtcNow.AddMinutes(10));
        var rawKey = await CriarChaveAgenteAsync();
        using var client = CriarClienteComApiKey(rawKey);

        var response = await client.PostAsJsonAsync(
            "/api/v1/agente/muse/responder",
            new ResponderMuseSolicitacaoRequest(id, "{json inválido"));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Responder_ComJwt_DeveRetornar403()
    {
        await _factory.ResetDatabaseAsync();
        var id = await SemearPendenteAsync(FamiliaDev, DateTime.UtcNow.AddMinutes(10));
        using var client = _factory.CreateClient();

        var response = await client.PostAsJsonAsync(
            "/api/v1/agente/muse/responder",
            new ResponderMuseSolicitacaoRequest(id, CompletionJsonValido));

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }
}
