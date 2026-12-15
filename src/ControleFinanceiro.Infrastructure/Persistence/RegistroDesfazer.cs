using ControleFinanceiro.SharedKernel.Common;

namespace ControleFinanceiro.Infrastructure.Persistence;

/// <summary>
/// Retrato de uma alteração gravada dentro de uma operação desfazível (valores antes/depois, sem
/// mascaramento): existe só para o "Desfazer" e é expurgado em poucos minutos — a trilha
/// permanente continua sendo <see cref="AuditTrailEntry"/>, com os dados sensíveis mascarados.
/// </summary>
public sealed class RegistroDesfazer : Entity
{
    private RegistroDesfazer()
    {
    }

    public Guid OperacaoId { get; private set; }

    public Guid? FamiliaId { get; private set; }

    public long Ordem { get; private set; }

    /// <summary>Nome do tipo de entidade no modelo do EF.</summary>
    public string Entidade { get; private set; } = string.Empty;

    public Guid EntidadeId { get; private set; }

    /// <summary>Created, Updated ou Deleted.</summary>
    public string Acao { get; private set; } = string.Empty;

    public string? AntesJson { get; private set; }

    public string? DepoisJson { get; private set; }

    public DateTime OcorridoEmUtc { get; private set; }

    public DateTime? DesfeitoEmUtc { get; private set; }

    public static RegistroDesfazer Criar(
        Guid operacaoId, Guid? familiaId, long ordem, string entidade, Guid entidadeId, string acao,
        string? antesJson, string? depoisJson, DateTime ocorridoEmUtc) => new()
    {
        OperacaoId = operacaoId,
        FamiliaId = familiaId,
        Ordem = ordem,
        Entidade = entidade,
        EntidadeId = entidadeId,
        Acao = acao,
        AntesJson = antesJson,
        DepoisJson = depoisJson,
        OcorridoEmUtc = ocorridoEmUtc
    };

    public void MarcarDesfeito(DateTime agoraUtc) => DesfeitoEmUtc = agoraUtc;
}
