using System.Net;
using ControleFinanceiro.Infrastructure.Investimentos;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;

namespace ControleFinanceiro.Infrastructure.Tests.Investimentos;

public sealed class BcbIndicadoresClientTests
{
    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(responder(request));
    }

    [Fact]
    public async Task ObterAsync_SerieComFalha_FicaNulaEAsDemaisSaoLidas()
    {
        var http = new HttpClient(new Handler(req => req.RequestUri!.AbsolutePath.Contains("4392")
            ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
            : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""[{"data":"01/12/2026","valor":"10,75"}]""") }))
        {
            BaseAddress = new Uri(BcbIndicadoresClient.BaseAddress)
        };

        var resultado = await new BcbIndicadoresClient(http, NullLogger<BcbIndicadoresClient>.Instance).ObterAsync(CancellationToken.None);

        resultado.SelicAnual.Should().Be(10.75m);
        resultado.CdiAnual.Should().BeNull();
        resultado.IpcaAcumulado12m.Should().Be(10.75m);
    }
}
