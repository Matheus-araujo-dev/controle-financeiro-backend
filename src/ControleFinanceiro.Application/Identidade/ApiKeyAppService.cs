using ControleFinanceiro.Application.Common.Exceptions;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Contracts.Auth;
using ControleFinanceiro.Domain.Identidade;
using ControleFinanceiro.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;
using System.Security.Cryptography;
using System.Text;

namespace ControleFinanceiro.Application.Identidade;

public sealed class ApiKeyAppService(
    IAppDbContext dbContext,
    ICurrentUser currentUser,
    IClock clock)
{
    /// <summary>
    /// Validade aplicada quando a criação não informa uma expiração explícita.
    /// Uma chave sem validade expõe o workspace indefinidamente caso vaze.
    /// </summary>
    private const int ValidadePadraoDias = 90;

    /// <summary>Validade máxima de uma chave (SEG-24): "nunca expira" não é opção.</summary>
    private const int ValidadeMaximaDias = 366;

    public async Task<ApiKeyCriadaResponse> CriarAsync(CriarApiKeyRequest request, CancellationToken ct)
    {
        var familiaId = ExigirFamiliaAdministrada();
        // A chave age como quem a criou: precisa ser uma pessoa (sessão), não outra chave.
        if (currentUser.AutenticadoPorApiKey
            || !Guid.TryParse(currentUser.UserId, out var usuarioId) || usuarioId == Guid.Empty)
            throw new ForbiddenException("Somente um membro autenticado pode criar API keys.");

        // Dono da chave: só quando quem cria é de fato membro da família (o modo de
        // desenvolvimento autentica usuários sem vínculo, que seguem gerando chaves sem dono).
        var donoEhMembro = await dbContext.MembrosFamilia.AsNoTracking()
            .AnyAsync(m => m.FamiliaId == familiaId && m.UsuarioId == usuarioId, ct);

        var expiraEm = ValidarExpiracao(request.ExpiraEmUtc);
        var escopo = string.IsNullOrWhiteSpace(request.Escopo)
            ? EscopoApiKey.Escrita
            : EscopoApiKey.Normalizar(request.Escopo)
                ?? throw Common.Validation.ValidationExceptionFactory.Create(
                    "Escopo", "Escopo inválido. Use Leitura, Escrita ou Worker.");

        var rawKey = GenerateRawKey();
        var keyHash = HashKey(rawKey);
        var keyPrefix = rawKey[..8];

        var apiKey = ApiKey.Criar(
            request.Nome,
            keyHash,
            keyPrefix,
            familiaId,
            expiraEmUtc: expiraEm,
            escopo: escopo,
            usuarioId: donoEhMembro ? usuarioId : null);

        dbContext.ApiKeys.Add(apiKey);
        await dbContext.SaveChangesAsync(ct);

        return new ApiKeyCriadaResponse(
            apiKey.Id,
            apiKey.Nome,
            keyPrefix,
            rawKey,
            familiaId,
            apiKey.Papel,
            apiKey.ExpiraEmUtc,
            apiKey.CreatedAtUtc,
            apiKey.Escopo,
            apiKey.UsuarioId);
    }

    public async Task<IReadOnlyList<ApiKeyResponse>> ListarAsync(CancellationToken ct)
    {
        var familiaId = ExigirFamiliaAdministrada();

        return await dbContext.ApiKeys
            .Where(k => k.FamiliaId == familiaId)
            .OrderByDescending(k => k.CreatedAtUtc)
            .Select(k => new ApiKeyResponse(
                k.Id,
                k.Nome,
                k.KeyPrefix,
                k.FamiliaId,
                k.Papel,
                k.Ativo,
                k.ExpiraEmUtc,
                k.UltimoUsoEmUtc,
                k.CreatedAtUtc,
                k.Escopo,
                k.UsuarioId,
                dbContext.Usuarios.Where(u => u.Id == k.UsuarioId).Select(u => u.Nome).FirstOrDefault()))
            .ToListAsync(ct);
    }

    public async Task<bool> RevogarAsync(Guid id, CancellationToken ct)
    {
        var familiaId = ExigirFamiliaAdministrada();

        var apiKey = await dbContext.ApiKeys
            .FirstOrDefaultAsync(k => k.Id == id && k.FamiliaId == familiaId, ct);

        if (apiKey is null)
            return false;

        apiKey.Revogar();
        await dbContext.SaveChangesAsync(ct);
        return true;
    }

    private DateTime ValidarExpiracao(DateTime? solicitada)
    {
        var agora = clock.UtcNow;
        if (solicitada is null)
            return agora.AddDays(ValidadePadraoDias);

        var expiraEm = solicitada.Value.Kind == DateTimeKind.Local ? solicitada.Value.ToUniversalTime() : solicitada.Value;
        if (expiraEm <= agora || expiraEm > agora.AddDays(ValidadeMaximaDias))
        {
            throw new ApplicationValidationException(
                "Validade da chave inválida.",
                new Dictionary<string, string[]>
                {
                    ["expiraEmUtc"] = [$"Informe uma data futura de até {ValidadeMaximaDias} dias."]
                });
        }

        return DateTime.SpecifyKind(expiraEm, DateTimeKind.Utc);
    }

    /// <summary>
    /// Mesmo critério usado por FamiliaAppService para ações de administrador:
    /// gerenciar chaves de API é uma ação de administrador do workspace. Sem
    /// isso, qualquer membro (inclusive Visualizador) poderia criar uma chave
    /// com papel "Agente" e ganhar escrita via agente — escalação de privilégio.
    /// </summary>
    private Guid ExigirFamiliaAdministrada()
    {
        var familiaId = currentUser.FamiliaId
            ?? throw new AuthenticationFailedException("Usuário sem família associada.");

        if (!string.Equals(currentUser.Papel, PapelFamilia.Administrador.ToString(), StringComparison.OrdinalIgnoreCase))
        {
            throw new ForbiddenException("Apenas administradores do workspace podem executar esta ação.");
        }

        return familiaId;
    }

    private static string GenerateRawKey()
    {
        var bytes = RandomNumberGenerator.GetBytes(48);
        return "cfk_" + Convert.ToBase64String(bytes)
            .Replace('+', '-')
            .Replace('/', '_')
            .TrimEnd('=');
    }

    internal static string HashKey(string key)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(key));
        return Convert.ToHexString(hash);
    }
}
