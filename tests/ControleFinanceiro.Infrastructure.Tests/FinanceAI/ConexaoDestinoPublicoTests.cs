using ControleFinanceiro.Infrastructure.FinanceAI;
using FluentAssertions;

namespace ControleFinanceiro.Infrastructure.Tests.FinanceAI;

/// <summary>
/// A checagem na conexão vale para o IP realmente resolvido (cobre DNS que
/// aponta para a rede interna e redirecionamentos), não só para o texto da URL.
/// </summary>
public sealed class ConexaoDestinoPublicoTests
{
    [Theory]
    [InlineData("http://127.0.0.1:9/v1/chat/completions")]
    [InlineData("http://localhost:9/v1/chat/completions")]
    [InlineData("http://[::1]:9/v1/chat/completions")]
    [InlineData("http://169.254.169.254/latest/meta-data")]
    [InlineData("http://10.0.0.1:9/")]
    public async Task ConexaoParaEnderecoInterno_DeveSerRecusadaAntesDeConectar(string url)
    {
        using var http = new HttpClient(ConexaoDestinoPublico.CriarHandler()) { Timeout = TimeSpan.FromSeconds(5) };

        var act = () => http.GetAsync(url);

        var erro = await act.Should().ThrowAsync<HttpRequestException>();
        erro.Which.ToString().Should().Contain(ConexaoDestinoPublico.MensagemRecusa);
    }
}
