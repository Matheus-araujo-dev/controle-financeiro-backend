namespace ControleFinanceiro.Application.Identidade;

public sealed class IdentidadeOptions
{
    public const string SectionName = "Identidade";

    /// <summary>
    /// Família usada no backfill dos dados pré-multi-tenant. Só é entregue (como
    /// administrador, enquanto estiver sem membros) ao login cujo e-mail verificado é
    /// <see cref="FamiliaPadraoEmailDono"/> (SEG-26).
    /// </summary>
    public Guid? FamiliaPadraoId { get; init; }

    /// <summary>
    /// E-mail do dono da <see cref="FamiliaPadraoId"/>. Vazio: a família padrão nunca é
    /// entregue no login — qualquer conta Google recém-criada ficaria com o histórico.
    /// </summary>
    public string? FamiliaPadraoEmailDono { get; init; }

    /// <summary>
    /// Remetente de WhatsApp sem vínculo cai na família padrão só quando isto está ligado
    /// (desenvolvimento). Em produção a mensagem é recusada (SEG-18).
    /// </summary>
    public bool AceitarRemetenteDesconhecidoNaFamiliaPadrao { get; init; }

    public int ConviteExpiracaoHoras { get; init; } = 72;
}
