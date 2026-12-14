using System.ComponentModel.DataAnnotations;

namespace ControleFinanceiro.Contracts.Auth;

/// <summary>
/// Confirmação da exclusão da conta. <c>Confirmacao</c> é o e-mail da própria conta, digitado pelo
/// usuário. <c>IdToken</c> é um id_token do Google emitido há poucos minutos para a mesma conta
/// (reautenticação); obrigatório quando o login é pelo Google.
/// </summary>
public sealed record ExcluirContaRequest(
    [Required][StringLength(320)] string Confirmacao,
    [StringLength(8192)] string? IdToken = null);

/// <summary>
/// Confirmação da exclusão da família (workspace) corrente. <c>Confirmacao</c> é o nome exato da
/// família. <c>IdToken</c> segue a mesma regra de <see cref="ExcluirContaRequest"/>.
/// </summary>
public sealed record ExcluirFamiliaRequest(
    [Required][StringLength(200)] string Confirmacao,
    [StringLength(8192)] string? IdToken = null);

/// <summary>O que foi feito no pedido de exclusão.</summary>
public sealed record ExclusaoDadosResponse(
    bool UsuarioAnonimizado,
    int FamiliasExpurgadas,
    int FamiliasComExpurgoPendente);
