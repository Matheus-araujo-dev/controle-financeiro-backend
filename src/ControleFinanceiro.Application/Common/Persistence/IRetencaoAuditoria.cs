namespace ControleFinanceiro.Application.Common.Persistence;

/// <summary>Remove da trilha de auditoria as linhas anteriores ao limite (SEG-11).</summary>
public interface IRetencaoAuditoria
{
    Task<int> RemoverAnterioresAsync(DateTime limiteUtc, CancellationToken cancellationToken);
}
