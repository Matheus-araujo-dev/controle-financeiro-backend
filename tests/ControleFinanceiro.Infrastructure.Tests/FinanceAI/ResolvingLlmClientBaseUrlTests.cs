using System.Net;
using ControleFinanceiro.Application.Common.Exceptions;
using ControleFinanceiro.Application.FinanceAI;
using ControleFinanceiro.Infrastructure.FinanceAI;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;

namespace ControleFinanceiro.Infrastructure.Tests.FinanceAI;

/// <summary>
/// A BaseUrl gravada pela família é dado de usuário: URL insegura já salva no
/// banco não gera requisição, e a válida sai pelo cliente que confere o IP.
/// </summary>
public sealed class ResolvingLlmClientBaseUrlTests
{
    private static readonly LlmRequest Pedido = new(LlmModelTier.Fast, "sistema", [new LlmMessage(LlmRole.User, "oi")]);

    [Theory]
    [InlineData("http://api.exemplo.com/v1")]
    [InlineData("https://169.254.169.254/v1")]
    [InlineData("https://10.0.0.7:8080/v1")]
    [InlineData("https://bridge.railway.internal/v1")]
    public async Task BaseUrlInseguraDaFamilia_NaoDeveGerarRequisicao(string baseUrl)
    {
        var fabrica = new FabricaEspia();
        var client = Criar(fabrica, Opcoes(baseUrl, definidaPelaFamilia: true));

        var act = () => client.CompleteAsync(Pedido, CancellationToken.None);

        await act.Should().ThrowAsync<LlmUnavailableException>();
        fabrica.Nomes.Should().BeEmpty();
    }

    [Fact]
    public async Task BaseUrlPublicaDaFamilia_DeveUsarClienteQueConfereOEndereco()
    {
        var fabrica = new FabricaEspia();
        var client = Criar(fabrica, Opcoes("https://api.exemplo.com/v1", definidaPelaFamilia: true));

        var act = () => client.CompleteAsync(Pedido, CancellationToken.None);

        await act.Should().ThrowAsync<LlmUnavailableException>(); // o stub responde 503
        fabrica.Nomes.Should().Equal(ResolvingLlmClient.ClienteBaseUrlDaFamilia);
    }

    [Fact]
    public async Task BaseUrlDoAppsettings_ContinuaLivreParaOOperador()
    {
        var fabrica = new FabricaEspia();
        var client = Criar(fabrica, Opcoes("http://localhost:11434/v1", definidaPelaFamilia: false));

        var act = () => client.CompleteAsync(Pedido, CancellationToken.None);

        await act.Should().ThrowAsync<LlmUnavailableException>(); // o stub responde 503
        fabrica.Nomes.Should().Equal("OpenAiCompatible");
    }

    private static LlmOptions Opcoes(string baseUrl, bool definidaPelaFamilia) => new()
    {
        Provider = "OpenAiCompatible",
        BaseUrl = baseUrl,
        ApiKey = "sk-teste",
        Enabled = true,
        DefinidaPelaFamilia = definidaPelaFamilia
    };

    private static ResolvingLlmClient Criar(IHttpClientFactory fabrica, LlmOptions opcoes) =>
        new(new ResolvedorFixo(opcoes), fabrica, museClient: null!, NullLoggerFactory.Instance);

    private sealed class ResolvedorFixo(LlmOptions opcoes) : ILlmEffectiveOptionsResolver
    {
        public Task<LlmOptions> ResolverAsync(CancellationToken cancellationToken) => Task.FromResult(opcoes);
    }

    private sealed class FabricaEspia : IHttpClientFactory
    {
        public List<string> Nomes { get; } = [];

        public HttpClient CreateClient(string name)
        {
            Nomes.Add(name);
            return new HttpClient(new Indisponivel());
        }
    }

    private sealed class Indisponivel : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { Content = new StringContent("{}") });
    }
}
