using System.Net;
using System.Text.Json;
using ControleFinanceiro.Application.Common.Alertas;
using ControleFinanceiro.Application.Common.Validation;
using Lib.Net.Http.WebPush;
using Lib.Net.Http.WebPush.Authentication;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using DomainPushSubscription = ControleFinanceiro.Domain.FinanceAI.PushSubscription;
using LibPushSubscription = Lib.Net.Http.WebPush.PushSubscription;

namespace ControleFinanceiro.Infrastructure.Alertas;

/// <summary>
/// Envia Web Push pela biblioteca Lib.Net.Http.WebPush: payload cifrado com <c>aes128gcm</c>
/// (RFC 8291/8188) e autenticação VAPID (RFC 8292). As chaves VAPID seguem o formato usual
/// (base64url do ponto público não comprimido de 65 bytes e do escalar privado de 32 bytes),
/// e <c>p256dh</c>/<c>auth</c> são os valores que o navegador entrega na inscrição.
/// </summary>
public sealed class WebPushService(
    HttpClient http,
    IOptions<VapidOptions> options,
    ILogger<WebPushService> logger) : IPushAlertaService
{
    private static readonly TimeSpan TempoDeVida = TimeSpan.FromDays(1);

    public string GetVapidPublicKey() => options.Value.PublicKey;

    public async Task<ResultadoEnvioPush> EnviarAsync(
        DomainPushSubscription subscription,
        string titulo,
        string corpo,
        CancellationToken cancellationToken)
    {
        var opts = options.Value;
        if (!opts.Enabled || string.IsNullOrWhiteSpace(opts.PublicKey) || string.IsNullOrWhiteSpace(opts.PrivateKey))
        {
            logger.LogDebug("VAPID desativado. Push para endpoint {Ep} não enviado.", subscription.Endpoint);
            return ResultadoEnvioPush.Falhou;
        }

        // Inscrição gravada antes da validação no cadastro (ou direto no banco): a URL
        // é dado do usuário e não pode apontar o servidor para a rede interna.
        if (!DestinoExternoSeguro.UrlPermitida(subscription.Endpoint))
        {
            logger.LogWarning("Push do usuário {UsuarioId} ignorado: o endpoint não é um endereço https público.", subscription.UsuarioId);
            return ResultadoEnvioPush.Falhou;
        }

        var inscricao = new LibPushSubscription { Endpoint = subscription.Endpoint };
        inscricao.SetKey(PushEncryptionKeyName.P256DH, subscription.P256dh);
        inscricao.SetKey(PushEncryptionKeyName.Auth, subscription.Auth);

        var mensagem = new PushMessage(JsonSerializer.Serialize(new { title = titulo, body = corpo }))
        {
            TimeToLive = (int)TempoDeVida.TotalSeconds
        };

        try
        {
            using var vapid = new VapidAuthentication(opts.PublicKey, opts.PrivateKey)
            {
                Subject = opts.Subject
            };
            var cliente = new PushServiceClient(http)
            {
                DefaultAuthentication = vapid,
                DefaultAuthenticationScheme = VapidAuthenticationScheme.Vapid
            };

            await cliente.RequestPushMessageDeliveryAsync(inscricao, mensagem, cancellationToken);

            logger.LogInformation("Push enviado → {Endpoint}: {Titulo}", subscription.Endpoint, titulo);
            return ResultadoEnvioPush.Enviado;
        }
        catch (PushServiceClientException ex) when (ex.StatusCode is HttpStatusCode.Gone or HttpStatusCode.NotFound)
        {
            logger.LogInformation("Push subscription expirada ({Status}): {Endpoint}", (int)ex.StatusCode, subscription.Endpoint);
            return ResultadoEnvioPush.InscricaoExpirada;
        }
        catch (PushServiceClientException ex)
        {
            logger.LogWarning("Push retornou {Status} para {Endpoint}: {Body}", (int)ex.StatusCode, subscription.Endpoint, ex.Body);
            return ResultadoEnvioPush.Falhou;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Erro ao enviar push para {Endpoint}.", subscription.Endpoint);
            return ResultadoEnvioPush.Falhou;
        }
    }
}
