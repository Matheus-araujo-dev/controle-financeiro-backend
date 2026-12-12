using System.Net;
using System.Text;
using ControleFinanceiro.Application.FinanceAI;
using ControleFinanceiro.Infrastructure.FinanceAI;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ControleFinanceiro.Infrastructure.Tests.FinanceAI;

/// <summary>
/// SEG-33: o corpo de erro do provedor de IA pode trazer a requisição ecoada
/// (prompt, dados da família) e, com URL customizada, qualquer coisa que o
/// destino responder. No log entra só um trecho.
/// </summary>
public sealed class CorpoErroProvedorTests
{
    private sealed class LoggerQueGuarda<T> : ILogger<T>
    {
        public List<string> Mensagens { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Mensagens.Add(formatter(state, exception));
    }

    private sealed class RespostaFixa(HttpStatusCode status, string corpo) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(status)
            {
                Content = new StringContent(corpo, Encoding.UTF8, "application/json")
            });
    }

    private static readonly string CorpoLongo = "inicio-" + new string('x', 5000) + "-SEGREDO-NO-FIM";

    private static LlmRequest Pergunta() => new(LlmModelTier.Fast, "system", [new LlmMessage(LlmRole.User, "olá")]);

    [Fact]
    public void Resumir_CorpoCurto_DevolveOTextoInteiro()
    {
        CorpoErroProvedor.Resumir("erro curto").Should().Be("erro curto");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Resumir_SemCorpo_DevolveMarcador(string? corpo)
    {
        CorpoErroProvedor.Resumir(corpo).Should().Be("(sem corpo)");
    }

    [Fact]
    public void Resumir_CorpoLongo_CortaEInformaOTamanhoOriginal()
    {
        var resumo = CorpoErroProvedor.Resumir(CorpoLongo);

        resumo.Should().StartWith("inicio-");
        resumo.Should().NotContain("SEGREDO-NO-FIM");
        resumo.Should().EndWith($"… [cortado; {CorpoLongo.Length} caracteres no total]");
        resumo.Length.Should().BeLessThan(CorpoErroProvedor.LimiteCaracteres + 60);
    }

    [Fact]
    public void Resumir_QuebrasDeLinha_ViramEspaco()
    {
        // Uma linha de log por erro: quebra de linha no corpo permitiria forjar entradas.
        CorpoErroProvedor.Resumir("linha1\r\nlinha2\nlinha3").Should().Be("linha1 linha2 linha3");
    }

    [Fact]
    public async Task ClienteAnthropic_ErroHttp_NaoLogaOCorpoInteiro()
    {
        var logger = new LoggerQueGuarda<AnthropicLlmClient>();
        var http = new HttpClient(new RespostaFixa(HttpStatusCode.BadRequest, CorpoLongo))
        {
            BaseAddress = new Uri("https://api.exemplo.com/v1/")
        };
        var client = new AnthropicLlmClient(http, Options.Create(new LlmOptions { FastModel = "m", ReasoningModel = "m" }), logger);

        var acao = async () => await client.CompleteAsync(Pergunta(), CancellationToken.None);
        await acao.Should().ThrowAsync<Exception>();

        logger.Mensagens.Should().Contain(m => m.Contains("inicio-"));
        logger.Mensagens.Should().NotContain(m => m.Contains("SEGREDO-NO-FIM"));
    }

    [Fact]
    public async Task ClienteOpenAiCompativel_ErroHttp_NaoLogaOCorpoInteiro()
    {
        var logger = new LoggerQueGuarda<OpenAiCompatibleLlmClient>();
        var http = new HttpClient(new RespostaFixa(HttpStatusCode.BadRequest, CorpoLongo))
        {
            BaseAddress = new Uri("https://api.exemplo.com/v1/")
        };
        var client = new OpenAiCompatibleLlmClient(http, Options.Create(new LlmOptions { FastModel = "m", ReasoningModel = "m" }), logger);

        var acao = async () => await client.CompleteAsync(Pergunta(), CancellationToken.None);
        await acao.Should().ThrowAsync<Exception>();

        logger.Mensagens.Should().Contain(m => m.Contains("inicio-"));
        logger.Mensagens.Should().NotContain(m => m.Contains("SEGREDO-NO-FIM"));
    }
}
