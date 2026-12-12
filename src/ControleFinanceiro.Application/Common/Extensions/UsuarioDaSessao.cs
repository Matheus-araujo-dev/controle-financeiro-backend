using ControleFinanceiro.Application.Common.Exceptions;
using ControleFinanceiro.SharedKernel.Abstractions;

namespace ControleFinanceiro.Application.Common.Extensions;

/// <summary>Usuário de carne e osso da requisição, para preferências pessoais (ARQ-10).</summary>
public static class UsuarioDaSessao
{
    /// <summary>
    /// Id do usuário autenticado. API key é credencial de integração: o "usuário" seria o Id da
    /// chave e qualquer gravação estouraria em FK — por isso 403, e não 500.
    /// </summary>
    public static Guid ExigirUsuarioId(this ICurrentUser currentUser)
    {
        if (currentUser.AutenticadoPorApiKey)
            throw new ForbiddenException("Preferências pessoais não estão disponíveis para API key.");

        return Guid.TryParse(currentUser.UserId, out var id) && id != Guid.Empty
            ? id
            : throw new AuthenticationFailedException("Usuário não autenticado.");
    }

    public static Guid ExigirFamiliaId(this ICurrentUser currentUser) =>
        currentUser.FamiliaId ?? throw new AuthenticationFailedException("Usuário sem família associada.");
}
