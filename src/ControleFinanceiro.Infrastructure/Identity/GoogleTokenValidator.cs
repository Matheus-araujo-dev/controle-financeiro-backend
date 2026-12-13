using ControleFinanceiro.Application.Common.Exceptions;
using ControleFinanceiro.Application.Identidade;
using Google.Apis.Auth;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ControleFinanceiro.Infrastructure.Identity;

public sealed class GoogleTokenValidator(IOptions<JwtOptions> options, ILogger<GoogleTokenValidator> logger) : IGoogleTokenValidator
{
    public async Task<GoogleUserInfo> ValidateAsync(string idToken, CancellationToken cancellationToken)
    {
        var clientId = options.Value.GoogleClientId;

        if (string.IsNullOrWhiteSpace(clientId))
        {
            throw new InvalidOperationException("Auth:GoogleClientId não está configurado.");
        }

        try
        {
            var payload = await GoogleJsonWebSignature.ValidateAsync(
                idToken,
                new GoogleJsonWebSignature.ValidationSettings
                {
                    Audience = [clientId]
                });

            return new GoogleUserInfo(
                payload.Subject,
                payload.Email,
                payload.Name ?? payload.Email,
                payload.Picture,
                EmailVerificado: payload.EmailVerified,
                Nonce: payload.Nonce,
                ExpiraEmUtc: payload.ExpirationTimeSeconds is { } exp
                    ? DateTimeOffset.FromUnixTimeSeconds(exp).UtcDateTime
                    : null);
        }
        catch (Exception exception) when (TokenMalformado(exception))
        {
            // O detalhe da biblioteca fica no log; o cliente recebe mensagem genérica (SEG-36).
            logger.LogInformation(exception, "id_token do Google recusado.");
            throw new AuthenticationFailedException("Token do Google inválido ou expirado. Faça login novamente.");
        }
    }

    /// <summary>
    /// Além de <see cref="InvalidJwtException"/>, a biblioteca do Google deixa escapar erros de parsing quando o
    /// token nem chega a ser um JWT (base64 inválido, cabeçalho que não é JSON, token vazio). Tudo isso é token
    /// recusado (401), não erro do servidor (500).
    /// </summary>
    private static bool TokenMalformado(Exception exception) =>
        exception is InvalidJwtException or FormatException or ArgumentException or Newtonsoft.Json.JsonException;
}

/// <summary>
/// <see cref="IRegistroUsoUnico"/> em memória do processo. Basta para a instância única
/// da API; com várias réplicas, o mesmo nonce poderia ser aceito uma vez em cada uma.
/// </summary>
public sealed class RegistroUsoUnicoMemoria(Microsoft.Extensions.Caching.Memory.IMemoryCache cache) : IRegistroUsoUnico
{
    private readonly object _trava = new();

    public bool TentarRegistrar(string escopo, string valor, DateTime expiraEmUtc)
    {
        var chave = $"uso-unico:{escopo}:{valor}";
        lock (_trava)
        {
            if (cache.TryGetValue(chave, out _))
            {
                return false;
            }

            Microsoft.Extensions.Caching.Memory.CacheExtensions.Set(cache, chave, true, new DateTimeOffset(DateTime.SpecifyKind(expiraEmUtc, DateTimeKind.Utc)));
            return true;
        }
    }
}
