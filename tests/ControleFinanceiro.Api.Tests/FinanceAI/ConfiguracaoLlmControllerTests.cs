using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Contracts.Auth;
using ControleFinanceiro.Contracts.FinanceAI;
using FluentAssertions;

namespace ControleFinanceiro.Api.Tests.FinanceAI;

/// <summary>
/// Testa GET/PUT/DELETE /api/v1/llm/configuracao via HTTP real (admin JWT de desenvolvimento).
/// </summary>
public sealed class ConfiguracaoLlmControllerTests(CustomWebApplicationFactory factory)
    : IClassFixture<CustomWebApplicationFactory>
{
    private readonly CustomWebApplicationFactory _factory = factory;

    private async Task<string> CriarChaveAgenteAsync()
    {
        using var adminClient = _factory.CreateClient();
        var response = await adminClient.PostAsJsonAsync("/api/v1/api-keys", new CriarApiKeyRequest("Worker Muse Teste", null));

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        var created = await response.Content.ReadFromJsonAsync<ApiKeyCriadaResponse>();
        return created!.Key;
    }

    private HttpClient CriarClienteComApiKey(string rawKey)
    {
        var client = _factory.CreateAnonymousClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", rawKey);
        return client;
    }

    [Fact]
    public async Task Obter_SemConfiguracao_DeveRetornarAppsettings()
    {
        await _factory.ResetDatabaseAsync();
        using var client = _factory.CreateClient();

        var resposta = await client.GetFromJsonAsync<ConfiguracaoLlmResponse>("/api/v1/llm/configuracao");

        resposta.Should().NotBeNull();
        resposta!.Provider.Should().Be("Anthropic");
        resposta.FastModel.Should().Be("claude-haiku-4-5-20251001");
        resposta.ReasoningModel.Should().Be("claude-sonnet-4-6");
        resposta.MaxTokens.Should().Be(1024);
        resposta.Enabled.Should().BeFalse();
        resposta.TemChaveConfigurada.Should().BeFalse();
        resposta.Ultimos4DaChave.Should().BeNull();
        resposta.OrigemConfiguracao.Should().Be("appsettings");
        resposta.SolicitacoesMusePendentes.Should().Be(0);
        resposta.AtualizadoEm.Should().BeNull();
    }

    [Fact]
    public async Task Salvar_MuseSemChave_DeveCriarConfiguracaoNoBanco()
    {
        await _factory.ResetDatabaseAsync();
        using var client = _factory.CreateClient();

        var response = await client.PutAsJsonAsync(
            "/api/v1/llm/configuracao",
            new SalvarConfiguracaoLlmRequest("Muse", null, "muse-fast", "muse-reasoning", 1024, true, null, false));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await response.Content.ReadFromJsonAsync<ConfiguracaoLlmResponse>();
        body!.Provider.Should().Be("Muse");
        body.OrigemConfiguracao.Should().Be("banco");
        body.TemChaveConfigurada.Should().BeFalse();
        body.Ultimos4DaChave.Should().BeNull();
        body.AtualizadoEm.Should().NotBeNull();

        var obtido = await client.GetFromJsonAsync<ConfiguracaoLlmResponse>("/api/v1/llm/configuracao");
        obtido!.Provider.Should().Be("Muse");
        obtido.OrigemConfiguracao.Should().Be("banco");
    }

    [Fact]
    public async Task Salvar_ComChave_NuncaDeveExporAChaveNaResposta()
    {
        await _factory.ResetDatabaseAsync();
        using var client = _factory.CreateClient();
        const string chave = "sk-teste-1234";

        var response = await client.PutAsJsonAsync(
            "/api/v1/llm/configuracao",
            new SalvarConfiguracaoLlmRequest("Anthropic", null, "haiku-x", "sonnet-y", 512, true, chave, false));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var rawBody = await response.Content.ReadAsStringAsync();
        rawBody.Should().NotContain(chave);

        var body = JsonSerializer.Deserialize<ConfiguracaoLlmResponse>(
            rawBody,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        body!.TemChaveConfigurada.Should().BeTrue();
        body.Ultimos4DaChave.Should().Be("1234");

        var obtidoRaw = await client.GetStringAsync("/api/v1/llm/configuracao");
        obtidoRaw.Should().NotContain(chave);
    }

    [Fact]
    public async Task Salvar_ProvedorInvalido_DeveRetornar400()
    {
        await _factory.ResetDatabaseAsync();
        using var client = _factory.CreateClient();

        var response = await client.PutAsJsonAsync(
            "/api/v1/llm/configuracao",
            new SalvarConfiguracaoLlmRequest("MiniMax", null, "fast", "reasoning", 1024, true, null, false));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Salvar_OpenAiCompatibleSemBaseUrl_DeveRetornar400()
    {
        await _factory.ResetDatabaseAsync();
        using var client = _factory.CreateClient();

        var response = await client.PutAsJsonAsync(
            "/api/v1/llm/configuracao",
            new SalvarConfiguracaoLlmRequest("OpenAiCompatible", null, "fast", "reasoning", 1024, true, null, false));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Theory]
    [InlineData("http://api.exemplo.com/v1")]
    [InlineData("https://127.0.0.1:8080/v1")]
    [InlineData("https://169.254.169.254/latest/meta-data")]
    [InlineData("https://postgres.railway.internal/v1")]
    [InlineData("https://192.168.0.10/v1")]
    public async Task Salvar_BaseUrlInseguraOuInterna_DeveRetornar400(string baseUrl)
    {
        await _factory.ResetDatabaseAsync();
        using var client = _factory.CreateClient();

        var response = await client.PutAsJsonAsync(
            "/api/v1/llm/configuracao",
            new SalvarConfiguracaoLlmRequest("OpenAiCompatible", baseUrl, "fast", "reasoning", 1024, true, "sk-teste-1234", false));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync()).Should().Contain("baseUrl");
    }

    [Fact]
    public async Task Salvar_BaseUrlHttpsPublica_DeveAceitar()
    {
        await _factory.ResetDatabaseAsync();
        using var client = _factory.CreateClient();

        var response = await client.PutAsJsonAsync(
            "/api/v1/llm/configuracao",
            new SalvarConfiguracaoLlmRequest("OpenAiCompatible", "https://api.exemplo.com/v1", "fast", "reasoning", 1024, true, "sk-teste-1234", false));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Remover_AposSalvar_DeveVoltarParaAppsettings()
    {
        await _factory.ResetDatabaseAsync();
        using var client = _factory.CreateClient();
        await client.PutAsJsonAsync(
            "/api/v1/llm/configuracao",
            new SalvarConfiguracaoLlmRequest("Muse", null, "muse-fast", "muse-reasoning", 1024, true, null, false));

        var deleteResponse = await client.DeleteAsync("/api/v1/llm/configuracao");

        deleteResponse.StatusCode.Should().Be(HttpStatusCode.NoContent);

        var obtido = await client.GetFromJsonAsync<ConfiguracaoLlmResponse>("/api/v1/llm/configuracao");
        obtido!.OrigemConfiguracao.Should().Be("appsettings");
    }

    [Fact]
    public async Task Endpoints_ComApiKey_DevemRetornar403()
    {
        await _factory.ResetDatabaseAsync();
        var rawKey = await CriarChaveAgenteAsync();
        using var client = CriarClienteComApiKey(rawKey);

        var getResponse = await client.GetAsync("/api/v1/llm/configuracao");
        getResponse.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var putResponse = await client.PutAsJsonAsync(
            "/api/v1/llm/configuracao",
            new SalvarConfiguracaoLlmRequest("Muse", null, "fast", "reasoning", 1024, true, null, false));
        putResponse.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var deleteResponse = await client.DeleteAsync("/api/v1/llm/configuracao");
        deleteResponse.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Endpoints_SemAutenticacao_DevemRetornar401()
    {
        using var client = _factory.CreateAnonymousClient();

        var getResponse = await client.GetAsync("/api/v1/llm/configuracao");
        getResponse.StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        var putResponse = await client.PutAsJsonAsync(
            "/api/v1/llm/configuracao",
            new SalvarConfiguracaoLlmRequest("Muse", null, "fast", "reasoning", 1024, true, null, false));
        putResponse.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }
}
