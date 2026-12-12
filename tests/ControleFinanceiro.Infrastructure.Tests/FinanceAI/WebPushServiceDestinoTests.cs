using System.Net;
using System.Security.Cryptography;
using ControleFinanceiro.Application.Common.Alertas;
using ControleFinanceiro.Domain.FinanceAI;
using ControleFinanceiro.Infrastructure.Alertas;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace ControleFinanceiro.Infrastructure.Tests.FinanceAI;

/// <summary>
/// SEG-31: inscrição de push gravada antes da validação (ou direto no banco)
/// com endpoint interno não pode gerar requisição no job diário.
/// </summary>
public sealed class WebPushServiceDestinoTests
{
    private sealed class HandlerEspia : HttpMessageHandler
    {
        public int Chamadas { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Chamadas++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Created));
        }
    }

    // Chaves reais (no formato que o serviço lê): sem elas a criptografia falharia
    // antes do envio e o teste passaria pelo motivo errado.
    private static (WebPushService Servico, HandlerEspia Handler, PushSubscription Inscricao) Montar(string endpoint)
    {
        using var navegador = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var handler = new HandlerEspia();
        var (servico, _) = WebPushServiceCriptografiaTests.Montar(handler);
        var inscricao = WebPushServiceCriptografiaTests.Inscricao(navegador, RandomNumberGenerator.GetBytes(16), endpoint);
        return (servico, handler, inscricao);
    }

    [Theory]
    [InlineData("http://fcm.googleapis.com/fcm/send/abc")]
    [InlineData("https://127.0.0.1:5432/")]
    [InlineData("https://169.254.169.254/latest/meta-data")]
    [InlineData("https://10.0.0.7/push")]
    [InlineData("https://bridge.railway.internal/enviar")]
    public async Task EndpointInseguro_NaoGeraRequisicao(string endpoint)
    {
        var (servico, handler, inscricao) = Montar(endpoint);

        var enviado = await servico.EnviarAsync(inscricao, "título", "corpo", CancellationToken.None);

        enviado.Should().Be(ResultadoEnvioPush.Falhou);
        handler.Chamadas.Should().Be(0);
    }

    [Fact]
    public async Task EndpointHttpsPublico_ContinuaSendoEnviado()
    {
        var (servico, handler, inscricao) = Montar("https://fcm.googleapis.com/fcm/send/abc");

        var enviado = await servico.EnviarAsync(inscricao, "título", "corpo", CancellationToken.None);

        enviado.Should().Be(ResultadoEnvioPush.Enviado);
        handler.Chamadas.Should().Be(1);
    }
}
