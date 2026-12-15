using System.ComponentModel.DataAnnotations;

namespace ControleFinanceiro.Contracts.Auth;

public sealed record CriarApiKeyRequest(
    [Required, StringLength(200)] string Nome,
    // Entre agora e 1 ano (validado no ApiKeyAppService; omitida = 90 dias).
    DateTime? ExpiraEmUtc = null,
    // Leitura, Escrita (padrão) ou Worker.
    [StringLength(20)] string? Escopo = null);

public sealed record ApiKeyResponse(
    Guid Id,
    string Nome,
    string KeyPrefix,
    Guid FamiliaId,
    string Papel,
    bool Ativo,
    DateTime? ExpiraEmUtc,
    DateTime? UltimoUsoEmUtc,
    DateTime CriadoEmUtc,
    string Escopo = "Escrita",
    // Membro dono da chave (nulo nas chaves antigas, que não agem como uma pessoa).
    Guid? UsuarioId = null,
    string? UsuarioNome = null);

public sealed record ApiKeyCriadaResponse(
    Guid Id,
    string Nome,
    string KeyPrefix,
    string Key,
    Guid FamiliaId,
    string Papel,
    DateTime? ExpiraEmUtc,
    DateTime CriadoEmUtc,
    string Escopo = "Escrita",
    Guid? UsuarioId = null);
