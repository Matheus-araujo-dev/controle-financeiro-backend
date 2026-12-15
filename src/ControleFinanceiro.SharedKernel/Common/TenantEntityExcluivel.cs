namespace ControleFinanceiro.SharedKernel.Common;

/// <summary>
/// Entidade que vai para a lixeira em vez de ser apagada: fica oculta pelo filtro global
/// "Lixeira", pode ser restaurada por <see cref="DiasRetencao"/> dias e depois é expurgada.
/// <see cref="ExclusaoId"/> agrupa o que saiu junto (ex.: a recorrência e as ocorrências dela),
/// para que a restauração devolva o conjunto inteiro.
/// </summary>
public interface IExcluivelLixeira
{
    DateTime? ExcluidoEmUtc { get; }

    Guid? ExclusaoId { get; }

    void MoverParaLixeira(DateTime agoraUtc, Guid exclusaoId);

    void RestaurarDaLixeira();
}

public abstract class TenantEntityExcluivel : TenantEntity, IExcluivelLixeira
{
    /// <summary>Dias em que um item excluído pode ser restaurado antes do expurgo definitivo.</summary>
    public const int DiasRetencao = 30;

    public DateTime? ExcluidoEmUtc { get; private set; }

    public Guid? ExclusaoId { get; private set; }

    public bool NaLixeira => ExcluidoEmUtc.HasValue;

    public void MoverParaLixeira(DateTime agoraUtc, Guid exclusaoId)
    {
        if (ExcluidoEmUtc.HasValue)
        {
            throw new InvalidOperationException("O registro já está na lixeira.");
        }

        ExcluidoEmUtc = agoraUtc;
        ExclusaoId = exclusaoId;
    }

    public void RestaurarDaLixeira()
    {
        ExcluidoEmUtc = null;
        ExclusaoId = null;
    }
}
