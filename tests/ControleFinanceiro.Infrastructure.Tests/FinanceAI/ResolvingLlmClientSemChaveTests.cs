using ControleFinanceiro.Application.Common.Exceptions;
using ControleFinanceiro.Application.FinanceAI;
using ControleFinanceiro.Infrastructure.FinanceAI;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;

namespace ControleFinanceiro.Infrastructure.Tests.FinanceAI;

/// <summary>
/// LOG-03: sem chave utilizável (desligado, chave vazia ou ilegível depois de um deploy) o usuário
/// recebia a resposta do dublê de teste. Agora a indisponibilidade é explícita.
/// </summary>
public sealed class ResolvingLlmClientSemChaveTests
{
    private static readonly LlmRequest Pedido = new(LlmModelTier.Fast, "sistema", [new LlmMessage(LlmRole.User, "oi")]);

    public static TheoryData<bool, string> SemChave() => new()
    {
        { false, "sk-teste" },
        { true, "" },
    };

    [Theory]
    [MemberData(nameof(SemChave))]
    public async Task CompleteAsync_SemChaveUtilizavel_LancaIndisponivelEmVezDeResponderComDuble(bool habilitado, string chave)
    {
        var client = Criar(new LlmOptions { Provider = "Anthropic", Enabled = habilitado, ApiKey = chave });

        var act = () => client.CompleteAsync(Pedido, CancellationToken.None);

        var erro = await act.Should().ThrowAsync<LlmUnavailableException>();
        erro.Which.Message.Should().Contain("chave");
    }

    [Fact]
    public async Task AnalisarImagemAsync_SemChaveUtilizavel_LancaIndisponivel()
    {
        var client = Criar(new LlmOptions { Provider = "Anthropic", Enabled = true, ApiKey = "" });

        var act = () => client.AnalisarImagemAsync("s", "u", "aW1n", "image/png", CancellationToken.None);

        await act.Should().ThrowAsync<LlmUnavailableException>();
    }

    [Fact]
    public void DubleDeTeste_NaoFazParteDoAssemblyDeProducao()
    {
        typeof(ResolvingLlmClient).Assembly.GetTypes()
            .Should().NotContain(t => t.Name == "FakeLlmClient");
    }

    private static ResolvingLlmClient Criar(LlmOptions opcoes) =>
        new(new ResolvedorFixo(opcoes), new FabricaQueNaoDeveSerUsada(), museClient: null!, NullLoggerFactory.Instance);

    private sealed class ResolvedorFixo(LlmOptions opcoes) : ILlmEffectiveOptionsResolver
    {
        public Task<LlmOptions> ResolverAsync(CancellationToken cancellationToken) => Task.FromResult(opcoes);
    }

    private sealed class FabricaQueNaoDeveSerUsada : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) =>
            throw new InvalidOperationException("Sem chave não deve haver chamada ao provedor.");
    }
}
