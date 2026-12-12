using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using ControleFinanceiro.Infrastructure.FinanceAI;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;

namespace ControleFinanceiro.Api.Filters;

/// <summary>
/// Autentica as chamadas do bridge Node.js: X-Internal-ApiKey e, com
/// WhatsappBridge:HmacSecret configurado, a assinatura HMAC-SHA256.
/// </summary>
/// <remarks>
/// Assinatura v1 (INF-04): X-Bridge-Signature = "v1=" + hex(HMAC(segredo, "{timestamp}.{nonce}.{corpo}")),
/// com X-Bridge-Timestamp (segundos Unix) dentro da janela e X-Bridge-Nonce nunca repetido nessa
/// janela (proteção contra replay). Durante a transição (AssinaturaObrigatoria=false) a assinatura
/// antiga X-Signature = hex(HMAC(segredo, corpo)) ainda é aceita quando a v1 não vem.
/// Roda como filtro de recurso, antes do model binding, para ler o corpo bruto.
/// </remarks>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class InternalApiKeyAttribute : Attribute, IFilterFactory
{
    public bool IsReusable => false;

    public IFilterMetadata CreateInstance(IServiceProvider serviceProvider) =>
        new InternalApiKeyFilter(
            serviceProvider.GetRequiredService<IOptions<WhatsappBridgeOptions>>(),
            serviceProvider.GetRequiredService<IMemoryCache>(),
            serviceProvider.GetService<TimeProvider>() ?? TimeProvider.System,
            serviceProvider.GetRequiredService<ILogger<InternalApiKeyFilter>>());
}

public sealed class InternalApiKeyFilter(
    IOptions<WhatsappBridgeOptions> options,
    IMemoryCache cache,
    TimeProvider timeProvider,
    ILogger<InternalApiKeyFilter> logger) : IAsyncResourceFilter
{
    private const string PrefixoV1 = "v1=";
    private static readonly object TravaNonce = new();

    public async Task OnResourceExecutionAsync(ResourceExecutingContext context, ResourceExecutionDelegate next)
    {
        var opcoes = options.Value;

        if (string.IsNullOrEmpty(opcoes.ApiKey))
        {
            context.Result = new StatusCodeResult(StatusCodes.Status503ServiceUnavailable);
            return;
        }

        var request = context.HttpContext.Request;
        var apiKey = request.Headers["X-Internal-ApiKey"].FirstOrDefault();
        if (!IguaisEmTempoConstante(apiKey ?? string.Empty, opcoes.ApiKey))
        {
            context.Result = new UnauthorizedResult();
            return;
        }

        if (string.IsNullOrEmpty(opcoes.HmacSecret))
        {
            if (opcoes.AssinaturaObrigatoria)
            {
                logger.LogError("Chamada do bridge rejeitada: WhatsappBridge:AssinaturaObrigatoria=true sem WhatsappBridge:HmacSecret.");
                context.Result = new StatusCodeResult(StatusCodes.Status503ServiceUnavailable);
                return;
            }

            logger.LogWarning(
                "Chamada do bridge aceita sem assinatura: WhatsappBridge:HmacSecret não está configurado. " +
                "Configure o mesmo segredo aqui e em HMAC_SECRET no bridge.");
            await next();
            return;
        }

        request.EnableBuffering();
        using var buffer = new MemoryStream();
        await request.Body.CopyToAsync(buffer, context.HttpContext.RequestAborted);
        request.Body.Position = 0;
        var corpo = buffer.ToArray();

        var valida = request.Headers.ContainsKey("X-Bridge-Signature")
            ? ValidarV1(request.Headers, corpo, opcoes)
            : ValidarLegada(request.Headers, corpo, opcoes);

        if (!valida)
        {
            context.Result = new UnauthorizedResult();
            return;
        }

        await next();
    }

    private bool ValidarV1(IHeaderDictionary headers, byte[] corpo, WhatsappBridgeOptions opcoes)
    {
        var assinatura = headers["X-Bridge-Signature"].FirstOrDefault() ?? string.Empty;
        var timestampTexto = headers["X-Bridge-Timestamp"].FirstOrDefault();
        var nonce = headers["X-Bridge-Nonce"].FirstOrDefault();

        if (!assinatura.StartsWith(PrefixoV1, StringComparison.Ordinal)
            || string.IsNullOrWhiteSpace(nonce) || nonce.Length > 128
            || !long.TryParse(timestampTexto, NumberStyles.None, CultureInfo.InvariantCulture, out var timestamp))
        {
            logger.LogWarning("Chamada do bridge rejeitada: cabeçalhos de assinatura v1 incompletos ou malformados.");
            return false;
        }

        var janela = TimeSpan.FromSeconds(Math.Max(1, opcoes.JanelaAssinaturaSegundos));
        var agora = timeProvider.GetUtcNow();
        DateTimeOffset momento;
        try
        {
            momento = DateTimeOffset.FromUnixTimeSeconds(timestamp);
        }
        catch (ArgumentOutOfRangeException)
        {
            logger.LogWarning("Chamada do bridge rejeitada: timestamp inválido.");
            return false;
        }

        if ((agora - momento).Duration() > janela)
        {
            logger.LogWarning("Chamada do bridge rejeitada: timestamp fora da janela de {Janela} s.", janela.TotalSeconds);
            return false;
        }

        var prefixo = Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture, $"{timestampTexto}.{nonce}."));
        var esperado = PrefixoV1 + Hmac(opcoes.HmacSecret, [.. prefixo, .. corpo]);
        if (!IguaisEmTempoConstante(assinatura, esperado))
        {
            logger.LogWarning("Chamada do bridge rejeitada: assinatura v1 inválida.");
            return false;
        }

        // Só registra o nonce depois da assinatura conferida, para um terceiro não "queimar"
        // nonces alheios. O registro dura duas janelas: cobre o timestamp até +janela no futuro.
        lock (TravaNonce)
        {
            var chave = "bridge-nonce:" + nonce;
            if (cache.TryGetValue(chave, out _))
            {
                logger.LogWarning("Chamada do bridge rejeitada: nonce repetido (possível replay).");
                return false;
            }

            cache.Set(chave, true, new MemoryCacheEntryOptions
            {
                AbsoluteExpirationRelativeToNow = janela * 2,
                Size = 1
            });
        }

        return true;
    }

    private bool ValidarLegada(IHeaderDictionary headers, byte[] corpo, WhatsappBridgeOptions opcoes)
    {
        if (opcoes.AssinaturaObrigatoria)
        {
            logger.LogWarning("Chamada do bridge rejeitada: assinatura v1 (timestamp e nonce) é obrigatória.");
            return false;
        }

        var assinatura = headers["X-Signature"].FirstOrDefault() ?? string.Empty;
        if (!IguaisEmTempoConstante(assinatura, Hmac(opcoes.HmacSecret, corpo)))
        {
            logger.LogWarning("Chamada do bridge rejeitada: assinatura inválida ou ausente.");
            return false;
        }

        logger.LogWarning(
            "Chamada do bridge aceita com a assinatura antiga (sem proteção contra replay). " +
            "Atualize o bridge e depois ligue WhatsappBridge:AssinaturaObrigatoria.");
        return true;
    }

    private static string Hmac(string segredo, byte[] dados) =>
        Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(segredo), dados)).ToLowerInvariant();

    private static bool IguaisEmTempoConstante(string recebido, string esperado) =>
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(recebido), Encoding.UTF8.GetBytes(esperado));
}
