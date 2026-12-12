using ControleFinanceiro.Application.Common.Extensions;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.Common.Validation;
using ControleFinanceiro.Domain.Financeiro;
using ControleFinanceiro.Domain.ImportacoesWhatsapp;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Application.ImportacoesWhatsapp;

public sealed class ImportacaoWhatsappSharedHelper(IAppDbContext dbContext)
{
    internal async Task<ImportacaoWhatsapp?> CarregarImportacaoAsync(Guid id, CancellationToken cancellationToken)
    {
        return await dbContext.ImportacoesWhatsapp
            .Include(x => x.Itens)
            .SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
    }

    internal async Task<ImportacaoWhatsapp?> CarregarImportacaoPorItemAsync(Guid itemId, CancellationToken cancellationToken)
    {
        var importacaoId = await dbContext.ItensImportadosWhatsapp
            .Where(x => x.Id == itemId)
            .Select(x => x.ImportacaoWhatsappId)
            .SingleOrDefaultAsync(cancellationToken);

        return importacaoId == Guid.Empty
            ? null
            : await CarregarImportacaoAsync(importacaoId, cancellationToken);
    }

    internal Task<bool> ImportacaoJaPossuiGeracaoFinanceiraAsync(Guid importacaoId, CancellationToken cancellationToken)
    {
        return dbContext.ContasPagar.AnyAsync(x => x.OrigemImportacaoWhatsappId == importacaoId, cancellationToken);
    }

    internal async Task RemoverGeracaoFinanceiraDaImportacaoAsync(Guid importacaoId, CancellationToken cancellationToken)
    {
        var contasGeradas = await dbContext.ContasPagar
            .Where(x => x.OrigemImportacaoWhatsappId == importacaoId)
            .ToListAsync(cancellationToken);

        if (contasGeradas.Count == 0)
        {
            return;
        }

        var contaIds = contasGeradas.Select(x => x.Id).ToArray();
        var movimentos = await dbContext.MovimentacoesFinanceiras
            .Where(x => x.ContaPagarId.HasValue)
            .WhereIn(x => x.ContaPagarId!.Value, contaIds)
            .ToListAsync(cancellationToken);

        await GarantirGeracaoSemPagamentosAsync(contasGeradas, movimentos, cancellationToken);
        var rateios = await dbContext.RateiosContaGerencial
            .Where(x => x.ContaPagarId.HasValue)
            .WhereIn(x => x.ContaPagarId!.Value, contaIds)
            .ToListAsync(cancellationToken);

        dbContext.MovimentacoesFinanceiras.RemoveRange(movimentos);
        dbContext.RateiosContaGerencial.RemoveRange(rateios);
        dbContext.ContasPagar.RemoveRange(contasGeradas);
    }

    /// <summary>
    /// INT-37: remove as contas a receber geradas na revisão dos itens (ao reconfirmar, rejeitar ou
    /// reprocessar), para que cada item tenha no máximo uma. Conta já recebida (liquidada/parcial
    /// ou com movimentação ativa) não é apagada: a operação é recusada pedindo o estorno antes.
    /// O chamador deve, na mesma gravação, desvincular a conta do item.
    /// </summary>
    internal async Task RemoverContasReceberGeradasAsync(
        IEnumerable<ItemImportadoWhatsapp> itens,
        CancellationToken cancellationToken)
    {
        var ids = itens.Where(x => x.ContaReceberId.HasValue).Select(x => x.ContaReceberId!.Value).Distinct().ToArray();
        if (ids.Length == 0)
        {
            return;
        }

        var contas = await dbContext.ContasReceber.WhereIn(x => x.Id, ids).ToListAsync(cancellationToken);
        var possuiRecebimento = contas.Any(x => x.StatusContaId == StatusConta.LiquidadaId || x.StatusContaId == StatusConta.ParcialId)
            || await dbContext.MovimentacoesFinanceiras
                .Where(x => x.ContaReceberId.HasValue && x.StatusMovimentacaoId != StatusMovimentacao.CanceladaId)
                .WhereIn(x => x.ContaReceberId!.Value, ids)
                .AnyAsync(cancellationToken);
        if (possuiRecebimento)
        {
            throw ValidationExceptionFactory.Create(
                "ContaReceberId",
                "A conta a receber gerada para este item já foi recebida. Estorne o recebimento antes de alterar o item.");
        }

        var rateios = await dbContext.RateiosContaGerencial
            .Where(x => x.ContaReceberId.HasValue)
            .WhereIn(x => x.ContaReceberId!.Value, ids)
            .ToListAsync(cancellationToken);
        var movimentosCancelados = await dbContext.MovimentacoesFinanceiras
            .Where(x => x.ContaReceberId.HasValue)
            .WhereIn(x => x.ContaReceberId!.Value, ids)
            .ToListAsync(cancellationToken);

        dbContext.MovimentacoesFinanceiras.RemoveRange(movimentosCancelados);
        dbContext.RateiosContaGerencial.RemoveRange(rateios);
        dbContext.ContasReceber.RemoveRange(contas);
    }

    /// <summary>
    /// INT-14: refazer a geração apaga fisicamente as contas da importação. Se alguma já foi paga
    /// (liquidada/parcial, com movimentação bancária ativa ou em fatura paga), apagar faria sumir o
    /// pagamento e mudaria o saldo realizado retroativamente — então a operação é recusada.
    /// </summary>
    private async Task GarantirGeracaoSemPagamentosAsync(
        IReadOnlyCollection<Domain.Financeiro.ContaPagar> contasGeradas,
        IReadOnlyCollection<MovimentacaoFinanceira> movimentos,
        CancellationToken cancellationToken)
    {
        var possuiContaPaga = contasGeradas.Any(x =>
                x.StatusContaId == StatusConta.LiquidadaId || x.StatusContaId == StatusConta.ParcialId)
            || movimentos.Any(x => x.StatusMovimentacaoId != StatusMovimentacao.CanceladaId);

        if (!possuiContaPaga)
        {
            var faturaIds = contasGeradas
                .Where(x => x.FaturaCartaoId.HasValue)
                .Select(x => x.FaturaCartaoId!.Value)
                .Distinct()
                .ToArray();
            possuiContaPaga = faturaIds.Length > 0 && await dbContext.FaturasCartao
                .Where(x => x.Status == StatusFaturaCartao.Paga)
                .WhereIn(x => x.Id, faturaIds)
                .AnyAsync(cancellationToken);
        }

        if (possuiContaPaga)
        {
            throw ValidationExceptionFactory.Create(
                "Status",
                "Esta importação possui contas já liquidadas (fatura paga). Estorne o pagamento antes de reabrir ou refazer o fechamento da fatura.");
        }
    }
}
