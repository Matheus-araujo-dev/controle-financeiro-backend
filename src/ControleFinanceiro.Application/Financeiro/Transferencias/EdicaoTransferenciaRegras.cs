using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.Financeiro.Fechamentos;
using ControleFinanceiro.Domain.Conciliacao;
using ControleFinanceiro.Domain.Financeiro;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Application.Financeiro.Transferencias;

/// <summary>
/// Quando uma transferência entre contas pode ser editada. Usado pela edição (que lança o motivo)
/// e pelo detalhe da movimentação (<c>PodeEditar</c>, para a tela mostrar o botão).
/// </summary>
public static class EdicaoTransferenciaRegras
{
    public const string MensagemNaoTransferencia =
        "Movimentações vinculadas a contas/faturas não podem ser editadas; use o estorno.";

    public const string MensagemCancelada = "Transferência cancelada não pode ser editada.";

    public const string MensagemConciliada =
        "Transferência conciliada com o extrato bancário não pode ser editada; desfaça a conciliação antes.";

    /// <summary>Motivo pelo qual a transferência não pode ser editada, ou null se pode.</summary>
    public static async Task<string?> MotivoBloqueioAsync(IAppDbContext db, Guid? transferenciaId, CancellationToken cancellationToken)
    {
        if (transferenciaId is null)
            return MensagemNaoTransferencia;

        var transferencia = await db.Transferencias.AsNoTracking()
            .Where(x => x.Id == transferenciaId.Value)
            .Select(x => new { x.Cancelada, x.DataTransferencia })
            .SingleOrDefaultAsync(cancellationToken);
        if (transferencia is null)
            return MensagemNaoTransferencia;

        var pernas = await db.MovimentacoesFinanceiras.AsNoTracking()
            .Where(x => x.TransferenciaId == transferenciaId.Value)
            .Select(x => new { x.Id, x.StatusMovimentacaoId })
            .ToListAsync(cancellationToken);

        if (transferencia.Cancelada || pernas.Any(x => x.StatusMovimentacaoId == StatusMovimentacao.CanceladaId))
            return MensagemCancelada;

        var ids = pernas.Select(x => x.Id).ToArray();
        var conciliada = await db.ItensConciliacao.AsNoTracking()
            .AnyAsync(x => x.MovimentacaoVinculadaId.HasValue
                && ids.Contains(x.MovimentacaoVinculadaId.Value)
                && x.StatusItem == StatusItemConciliacao.Conciliado, cancellationToken);
        if (conciliada)
            return MensagemConciliada;

        var competencia = CompetenciaFechadaGuarda.Competencia(transferencia.DataTransferencia);
        var fechada = await db.FechamentosMensais.AsNoTracking()
            .AnyAsync(x => x.Competencia == competencia && x.Status == StatusFechamentoMensal.Fechado, cancellationToken);
        return fechada
            ? $"O mês {competencia} está fechado. Reabra o fechamento para incluir ou alterar lançamentos desse mês."
            : null;
    }
}
