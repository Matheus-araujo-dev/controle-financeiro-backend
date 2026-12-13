using System.Net;
using System.Text;
using System.Text.Json;
using ControleFinanceiro.Application.Common.Exceptions;
using ControleFinanceiro.Application.FinanceAI;
using ControleFinanceiro.Infrastructure.FinanceAI;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace ControleFinanceiro.Infrastructure.Tests.FinanceAI;

public sealed class OpenAiCompatibleLlmClientTests
{
    private sealed class StubHandler(HttpStatusCode status, string responseBody) : HttpMessageHandler
    {
        public string? CapturedBody { get; private set; }
        public Uri? CapturedUri { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            CapturedUri = request.RequestUri;
            CapturedBody = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(status)
            {
                Content = new StringContent(responseBody, Encoding.UTF8, "application/json")
            };
        }
    }

    private static (OpenAiCompatibleLlmClient client, StubHandler handler) CriarClient(
        HttpStatusCode status,
        string responseBody,
        LlmOptions? options = null)
    {
        var handler = new StubHandler(status, responseBody);
        var httpClient = new HttpClient(handler) { BaseAddress = new Uri("https://api.minimax.chat/v1/") };
        options ??= new LlmOptions { FastModel = "fast-x", ReasoningModel = "reason-y", MaxTokens = 555 };
        var client = new OpenAiCompatibleLlmClient(
            httpClient,
            Options.Create(options),
            NullLogger<OpenAiCompatibleLlmClient>.Instance);
        return (client, handler);
    }

    private static LlmRequest PerguntaSimples(LlmModelTier tier = LlmModelTier.Fast) =>
        new(tier, "system", [new LlmMessage(LlmRole.User, "olá")]);

    [Fact]
    public async Task CompleteAsync_DeveParsearTextoUsoEStopReason()
    {
        const string resposta = """
            {"choices":[{"message":{"content":"Resposta do modelo"},"finish_reason":"stop"}],
             "usage":{"prompt_tokens":12,"completion_tokens":34}}
            """;
        var (client, handler) = CriarClient(HttpStatusCode.OK, resposta);

        var completion = await client.CompleteAsync(PerguntaSimples(), CancellationToken.None);

        completion.Text.Should().Be("Resposta do modelo");
        completion.StopReason.Should().Be("end_turn");
        completion.Usage.InputTokens.Should().Be(12);
        completion.Usage.OutputTokens.Should().Be(34);
        completion.ToolCalls.Should().BeEmpty();
        handler.CapturedUri!.AbsolutePath.Should().EndWith("chat/completions");
    }

    // LOG-11: "length" (cortada pelo limite) chega ao agente como "max_tokens", igual ao Anthropic.
    [Fact]
    public async Task CompleteAsync_FinishReasonLength_ViraMaxTokens()
    {
        const string resposta = """{"choices":[{"message":{"content":"corta"},"finish_reason":"length"}],"usage":{"prompt_tokens":1,"completion_tokens":1}}""";
        var (client, _) = CriarClient(HttpStatusCode.OK, resposta);

        var completion = await client.CompleteAsync(PerguntaSimples(), CancellationToken.None);

        completion.StopReason.Should().Be("max_tokens");
    }

    [Fact]
    public async Task CompleteAsync_DeveExtrairToolCalls()
    {
        const string resposta = """
            {"choices":[{"message":{"content":null,"tool_calls":[
                {"id":"call-1","function":{"name":"buscar_saldo","arguments":"{\"conta\":\"x\"}"}}]},
                "finish_reason":"tool_calls"}],
             "usage":{"prompt_tokens":1,"completion_tokens":2}}
            """;
        var (client, _) = CriarClient(HttpStatusCode.OK, resposta);

        var completion = await client.CompleteAsync(PerguntaSimples(), CancellationToken.None);

        completion.StopReason.Should().Be("tool_use");
        completion.ToolCalls.Should().ContainSingle();
        var tool = completion.ToolCalls[0];
        tool.ToolName.Should().Be("buscar_saldo");
        tool.ToolUseId.Should().Be("call-1");
        tool.InputJson.Should().Contain("\"conta\"").And.Contain("x");
    }

    [Theory]
    [InlineData(LlmModelTier.Fast, "fast-x")]
    [InlineData(LlmModelTier.Reasoning, "reason-y")]
    public async Task CompleteAsync_DeveSelecionarModeloPorTier(LlmModelTier tier, string modeloEsperado)
    {
        const string resposta = """{"choices":[{"message":{"content":"ok"},"finish_reason":"stop"}],"usage":{"prompt_tokens":0,"completion_tokens":0}}""";
        var (client, handler) = CriarClient(HttpStatusCode.OK, resposta);

        await client.CompleteAsync(PerguntaSimples(tier), CancellationToken.None);

        using var doc = JsonDocument.Parse(handler.CapturedBody!);
        doc.RootElement.GetProperty("model").GetString().Should().Be(modeloEsperado);
        doc.RootElement.GetProperty("max_tokens").GetInt32().Should().Be(555);
    }

    [Fact]
    public async Task CompleteAsync_ComSaldoInsuficiente402_DeveLancarLlmUnavailableComStatusDoProvedor()
    {
        const string erroProvedor = """{"type":"error","error":{"type":"insufficient_balance_error","message":"insufficient balance (1008)"}}""";
        var (client, _) = CriarClient((HttpStatusCode)402, erroProvedor);

        var acao = async () => await client.CompleteAsync(PerguntaSimples(), CancellationToken.None);

        var excecao = await acao.Should().ThrowAsync<LlmUnavailableException>();
        excecao.Which.ProviderStatusCode.Should().Be(402);
        excecao.Which.ProviderError.Should().Contain("insufficient balance");
        excecao.Which.Message.Should().Be("O serviço de IA está indisponível no momento. Tente novamente mais tarde.");
    }

    [Fact]
    public async Task CompleteAsync_ComErroHttp_DeveLancarLlmUnavailable()
    {
        var (client, _) = CriarClient(HttpStatusCode.InternalServerError, "boom");

        var acao = async () => await client.CompleteAsync(PerguntaSimples(), CancellationToken.None);

        var excecao = await acao.Should().ThrowAsync<LlmUnavailableException>();
        excecao.Which.ProviderStatusCode.Should().Be(500);
    }
}
