namespace ControleFinanceiro.SharedKernel.Abstractions;

public interface ICurrentUser
{
    bool IsAuthenticated { get; }
    string? UserId { get; }
    string? UserEmail { get; }
    Guid? WorkspaceId { get; }
    Guid? FamiliaId { get; }
    string? Papel { get; }

    /// <summary>
    /// A requisição veio com uma API key (credencial de integração): <see cref="UserId"/> é o Id
    /// da chave, não de um usuário — preferências pessoais não se aplicam (ARQ-10).
    /// </summary>
    bool AutenticadoPorApiKey => false;

    /// <summary>Escopo da API key (Leitura, Escrita, Worker ou Legado); nulo para login de pessoa.</summary>
    string? EscopoApiKey => null;

    /// <summary>Sessão (refresh token) que emitiu o access token corrente, quando houver.</summary>
    Guid? SessaoId => null;

    /// <summary>Canal da requisição para a auditoria (ver <c>OrigemAuditoria</c>); nulo fora de HTTP.</summary>
    string? CanalRequisicao => null;
}
