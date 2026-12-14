using ControleFinanceiro.SharedKernel.Common;

namespace ControleFinanceiro.Domain.Identidade;

public sealed class Usuario : AuditableEntity
{
    private Usuario()
    {
    }

    public string GoogleSubject { get; private set; } = string.Empty;

    public string Email { get; private set; } = string.Empty;

    public string Nome { get; private set; } = string.Empty;

    public string? AvatarUrl { get; private set; }

    public Guid? FamiliaAtivaId { get; private set; }

    public bool Ativo { get; private set; }

    public static Usuario Criar(string googleSubject, string email, string nome, string? avatarUrl)
    {
        if (string.IsNullOrWhiteSpace(googleSubject))
        {
            throw new ArgumentException("GoogleSubject é obrigatório.", nameof(googleSubject));
        }

        if (string.IsNullOrWhiteSpace(email))
        {
            throw new ArgumentException("Email é obrigatório.", nameof(email));
        }

        var usuario = new Usuario
        {
            GoogleSubject = googleSubject.Trim(),
            Ativo = true
        };

        usuario.AtualizarPerfil(email, nome, avatarUrl);
        return usuario;
    }

    public void AtualizarPerfil(string email, string nome, string? avatarUrl)
    {
        if (string.IsNullOrWhiteSpace(email))
        {
            throw new ArgumentException("Email é obrigatório.", nameof(email));
        }

        // Minúsculas como no ConviteFamilia (LOG-18): o convite precisa casar com o e-mail do login.
        Email = email.Trim().ToLowerInvariant();
        Nome = string.IsNullOrWhiteSpace(nome) ? email.Trim() : nome.Trim();
        AvatarUrl = string.IsNullOrWhiteSpace(avatarUrl) ? null : avatarUrl.Trim();
    }

    public void DefinirFamiliaAtiva(Guid familiaId)
    {
        if (familiaId == Guid.Empty)
        {
            throw new ArgumentException("Família é obrigatória.", nameof(familiaId));
        }

        FamiliaAtivaId = familiaId;
    }

    public void Desativar() => Ativo = false;

    /// <summary>
    /// Anonimiza dados pessoais identificáveis conforme Art. 18 da LGPD (direito ao esquecimento).
    /// O registro fica (autoria de lançamentos e trilha de auditoria apontam para ele), sem PII.
    /// O GoogleSubject recebe um valor próprio do usuário: a coluna tem índice único e um valor
    /// comum a todos os anonimizados fazia o segundo pedido de exclusão falhar.
    /// </summary>
    /// <summary>
    /// R2-BE-40: o Google confirmou este e-mail para outra conta (endereço reatribuído ou conta
    /// recriada). O cadastro antigo continua existindo, mas deixa de responder pelo e-mail.
    /// </summary>
    public void LiberarEmail() => Email = $"email-reatribuido-{Id:N}@anonimizado.local";

    public void AnonimizarDados(string emailAnonimizado)
    {
        Email = emailAnonimizado;
        Nome = "Usuário Removido";
        AvatarUrl = null;
        GoogleSubject = $"removido-{Id:N}";
        Ativo = false;
    }
}
