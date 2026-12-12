using System.ComponentModel.DataAnnotations;
using ControleFinanceiro.Contracts.Auth;

namespace ControleFinanceiro.Contracts.Familias;

public sealed record MembroFamiliaResponse(
    Guid Id,
    Guid UsuarioId,
    string Nome,
    string Email,
    string? AvatarUrl,
    string Papel);

public sealed record ConviteFamiliaResponse(
    Guid Id,
    string EmailConvidado,
    string Papel,
    string Status,
    DateTime ExpiraEmUtc);

public sealed record FamiliaDetalheResponse(
    Guid Id,
    string Nome,
    string MeuPapel,
    IReadOnlyList<MembroFamiliaResponse> Membros,
    IReadOnlyList<ConviteFamiliaResponse> ConvitesPendentes);

public sealed record ParticipacaoFamiliaResponse(
    Guid Id,
    string Nome,
    string MeuPapel,
    bool Ativa);

public sealed record CriarConviteFamiliaRequest(
    [Required][EmailAddress][StringLength(320)] string Email,
    [Required][StringLength(30)] string Papel);

public sealed record ConviteCriadoResponse(
    Guid Id,
    string EmailConvidado,
    string Papel,
    DateTime ExpiraEmUtc,
    string Token);

public sealed record ConviteDetalhePublicoResponse(
    string NomeFamilia,
    string EmailConvidado,
    string Papel,
    bool Valido);

public sealed record AlterarPapelMembroRequest([Required][StringLength(30)] string Papel);

public sealed record RenomearFamiliaRequest([Required][StringLength(200)] string Nome);

public sealed record CriarWorkspaceRequest([StringLength(200)] string? Nome);

/// <summary>Convite pendente para o e-mail do usuário logado (aceite explícito, SEG-22).</summary>
public sealed record ConviteRecebidoResponse(
    Guid Id,
    Guid FamiliaId,
    string NomeFamilia,
    string Papel,
    DateTime ExpiraEmUtc);

public sealed record SelecionarFamiliaResponse(AuthTokenResponse Sessao);
