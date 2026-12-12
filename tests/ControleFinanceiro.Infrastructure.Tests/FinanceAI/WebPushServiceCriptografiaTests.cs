using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ControleFinanceiro.Application.Common.Alertas;
using ControleFinanceiro.Domain.FinanceAI;
using ControleFinanceiro.Infrastructure.Alertas;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace ControleFinanceiro.Infrastructure.Tests.FinanceAI;

/// <summary>
/// LOG-06: a mensagem enviada ao serviço de push precisa ser decifrável pelo navegador
/// segundo a RFC 8291 (aes128gcm, RFC 8188). O teste faz o papel do navegador: decifra o corpo
/// com a chave privada da inscrição e o segredo de autenticação, sem reaproveitar o código do serviço.
/// </summary>
public sealed class WebPushServiceCriptografiaTests
{
    private const string Endpoint = "https://fcm.googleapis.com/fcm/send/abc";

    [Fact]
    public async Task EnviarAsync_CorpoCifradoSegundoRfc8291_NavegadorDecifraOConteudo()
    {
        using var navegador = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var authSecret = RandomNumberGenerator.GetBytes(16);
        var handler = new HandlerEspia(HttpStatusCode.Created);
        var (servico, vapidPublica) = Montar(handler);
        var inscricao = Inscricao(navegador, authSecret);

        var resultado = await servico.EnviarAsync(inscricao, "Vencimento", "Conta de luz vence amanhã", CancellationToken.None);

        resultado.Should().Be(ResultadoEnvioPush.Enviado);
        var request = handler.Requisicao!;
        request.Content!.Headers.ContentEncoding.Should().ContainSingle().Which.Should().Be("aes128gcm");
        request.Headers.TryGetValues("TTL", out _).Should().BeTrue();
        var autorizacao = string.Join(",", request.Headers.GetValues("Authorization"));
        autorizacao.Should().StartWith("vapid t=").And.Contain($"k={vapidPublica}");

        var claro = Decifrar(handler.Corpo!, navegador, authSecret);
        using var json = JsonDocument.Parse(claro);
        json.RootElement.GetProperty("title").GetString().Should().Be("Vencimento");
        json.RootElement.GetProperty("body").GetString().Should().Be("Conta de luz vence amanhã");
    }

    [Theory]
    [InlineData(HttpStatusCode.Gone)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task EnviarAsync_InscricaoExpirada_InformaParaDesativar(HttpStatusCode status)
    {
        using var navegador = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var (servico, _) = Montar(new HandlerEspia(status));

        var resultado = await servico.EnviarAsync(
            Inscricao(navegador, RandomNumberGenerator.GetBytes(16)), "t", "c", CancellationToken.None);

        resultado.Should().Be(ResultadoEnvioPush.InscricaoExpirada);
    }

    [Fact]
    public async Task EnviarAsync_ErroDoServicoDePush_Falhou()
    {
        using var navegador = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var (servico, _) = Montar(new HandlerEspia(HttpStatusCode.BadRequest));

        var resultado = await servico.EnviarAsync(
            Inscricao(navegador, RandomNumberGenerator.GetBytes(16)), "t", "c", CancellationToken.None);

        resultado.Should().Be(ResultadoEnvioPush.Falhou);
    }

    internal static (WebPushService Servico, string VapidPublica) Montar(HttpMessageHandler handler)
    {
        // Formato usual das chaves VAPID (o mesmo do `web-push generate-vapid-keys`):
        // ponto público não comprimido (65 bytes) e escalar privado (32 bytes), em base64url.
        using var vapid = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var parametros = vapid.ExportParameters(includePrivateParameters: true);
        var publica = Base64Url([0x04, .. parametros.Q.X!, .. parametros.Q.Y!]);
        var servico = new WebPushService(
            new HttpClient(handler),
            Options.Create(new VapidOptions
            {
                Enabled = true,
                PublicKey = publica,
                PrivateKey = Base64Url(parametros.D!),
                Subject = "mailto:alertas@example.com"
            }),
            NullLogger<WebPushService>.Instance);
        return (servico, publica);
    }

    internal static PushSubscription Inscricao(ECDiffieHellman navegador, byte[] authSecret, string endpoint = Endpoint) =>
        PushSubscription.Registrar(
            Guid.NewGuid(), Guid.NewGuid(), endpoint,
            Base64Url(PontoPublico(navegador)),
            Base64Url(authSecret));

    private static byte[] PontoPublico(ECDiffieHellman chave)
    {
        var q = chave.ExportParameters(false).Q;
        return [0x04, .. q.X!, .. q.Y!];
    }

    /// <summary>Decifra como o navegador (RFC 8291 seção 3.4 e RFC 8188 seção 2).</summary>
    private static string Decifrar(byte[] corpo, ECDiffieHellman navegador, byte[] authSecret)
    {
        var salt = corpo[..16];
        var tamanhoRegistro = (corpo[16] << 24) | (corpo[17] << 16) | (corpo[18] << 8) | corpo[19];
        var tamanhoIdChave = corpo[20];
        tamanhoIdChave.Should().Be(65, "o keyid do aes128gcm do Web Push é a chave pública efêmera do servidor");
        var publicaServidor = corpo[21..(21 + tamanhoIdChave)];
        var registro = corpo[(21 + tamanhoIdChave)..];
        registro.Length.Should().BeLessThanOrEqualTo(tamanhoRegistro);

        using var servidor = ECDiffieHellman.Create(new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            Q = new ECPoint { X = publicaServidor[1..33], Y = publicaServidor[33..65] }
        });
        var segredoEcdh = navegador.DeriveRawSecretAgreement(servidor.PublicKey);

        byte[] keyInfo = [.. Encoding.ASCII.GetBytes("WebPush: info"), 0x00, .. PontoPublico(navegador), .. publicaServidor];
        var ikm = HKDF.DeriveKey(HashAlgorithmName.SHA256, segredoEcdh, 32, authSecret, keyInfo);
        var prk = HKDF.Extract(HashAlgorithmName.SHA256, ikm, salt);
        var cek = HKDF.Expand(HashAlgorithmName.SHA256, prk, 16, [.. Encoding.ASCII.GetBytes("Content-Encoding: aes128gcm"), 0x00]);
        var nonce = HKDF.Expand(HashAlgorithmName.SHA256, prk, 12, [.. Encoding.ASCII.GetBytes("Content-Encoding: nonce"), 0x00]);

        var cifrado = registro[..^16];
        var tag = registro[^16..];
        var claro = new byte[cifrado.Length];
        using (var aes = new AesGcm(cek, 16))
        {
            aes.Decrypt(nonce, cifrado, tag, claro);
        }

        // Registro único: conteúdo, delimitador 0x02 e zeros de preenchimento.
        var fim = claro.Length - 1;
        while (fim >= 0 && claro[fim] == 0x00) fim--;
        claro[fim].Should().Be(0x02, "o último registro termina com o delimitador 0x02");
        return Encoding.UTF8.GetString(claro, 0, fim);
    }

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private sealed class HandlerEspia(HttpStatusCode status) : HttpMessageHandler
    {
        public HttpRequestMessage? Requisicao { get; private set; }
        public byte[]? Corpo { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requisicao = request;
            Corpo = request.Content is null ? null : await request.Content.ReadAsByteArrayAsync(cancellationToken);
            return new HttpResponseMessage(status);
        }
    }
}
