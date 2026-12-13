using ControleFinanceiro.Application.Common.Exceptions;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.Common.Validation;
using ControleFinanceiro.Application.Financeiro.ContasPagar;
using ControleFinanceiro.Application.Financeiro.ContasReceber;
using ControleFinanceiro.Contracts.Conciliacao;
using ControleFinanceiro.Contracts.Financeiro.ContasPagar;
using ControleFinanceiro.Contracts.Financeiro.ContasReceber;
using ControleFinanceiro.Domain.Conciliacao;
using ControleFinanceiro.SharedKernel.Abstractions;
using FluentValidation;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Application.Conciliacao;

/// <summary>
/// UX-W-22: cria o lançamento de um item do extrato bancário que não tem movimentação e já concilia o
/// item, numa transação. Débito vira conta a pagar e crédito vira conta a receber, liquidadas na conta
/// bancária do extrato, na data e no valor do item; a liquidação gera a movimentação vinculada.
/// </summary>
public sealed class LancamentoItemExtratoAppService(
    IAppDbContext dbContext,
    IAtomicOperation atomico,
    IContaPagarCriacaoService contasPagar,
    IContaReceberCriacaoService contasReceber,
    IValidator<CriarContaPagarRequest> validadorContaPagar,
    IValidator<CriarContaReceberRequest> validadorContaReceber)
{
    /// <summary>Nulo quando a conciliação (da família corrente) ou o item não existem.</summary>
    public Task<LancamentoItemExtratoResponse?> CriarAsync(
        Guid conciliacaoId,
        Guid itemId,
        CriarLancamentoItemExtratoRequest request,
        CancellationToken cancellationToken) =>
        atomico.ExecutarAsync(async () =>
        {
            var conciliacao = await dbContext.Conciliacoes
                .Include(c => c.Itens)
                .SingleOrDefaultAsync(c => c.Id == conciliacaoId && c.FaturaId == null, cancellationToken);
            var item = conciliacao?.Itens.SingleOrDefault(i => i.Id == itemId);
            if (conciliacao is null || item is null) return null;

            if (item.StatusItem != StatusItemConciliacao.Pendente)
                throw Erro("Este item do extrato já foi conciliado ou ignorado.");

            var contaBancariaId = conciliacao.ContaBancariaId!.Value;
            var valor = Math.Abs(item.Valor);
            Guid? contaPagarId = null, contaReceberId = null;
            Guid movimentacaoId;
            if (item.Valor < 0)
            {
                var criar = new CriarContaPagarRequest(
                    null, Documento(item.Documento), item.Data, request.ResponsavelId, request.ContraparteId, item.Data,
                    request.FormaPagamentoId, null, contaBancariaId, item.Data, valor, 0, 0, 0, 1,
                    request.Descricao?.Trim() ?? string.Empty, request.Observacao, request.Rateios ?? [], null);
                await ValidarAsync(validadorContaPagar, criar, cancellationToken);
                contaPagarId = (await contasPagar.CriarAsync(criar, cancellationToken)).Id;
                movimentacaoId = await MovimentacaoDaLiquidacaoAsync(m => m.ContaPagarId == contaPagarId, cancellationToken);
            }
            else
            {
                var criar = new CriarContaReceberRequest(
                    Documento(item.Documento), item.Data, request.ResponsavelId, request.ContraparteId, item.Data,
                    request.FormaPagamentoId, null, contaBancariaId, item.Data, valor, 0, 0, 0, 1,
                    request.Descricao?.Trim() ?? string.Empty, request.Observacao, request.Rateios ?? [], null);
                await ValidarAsync(validadorContaReceber, criar, cancellationToken);
                contaReceberId = (await contasReceber.CriarAsync(criar, cancellationToken)).Id;
                movimentacaoId = await MovimentacaoDaLiquidacaoAsync(m => m.ContaReceberId == contaReceberId, cancellationToken);
            }

            conciliacao.ConciliarItem(itemId, movimentacaoId);
            await dbContext.SaveChangesAsync(cancellationToken);
            return new LancamentoItemExtratoResponse(itemId, movimentacaoId, contaPagarId, contaReceberId);
        }, cancellationToken);

    // O documento do extrato vira número do documento da conta, até o limite do campo.
    private static string? Documento(string? documento) =>
        string.IsNullOrWhiteSpace(documento) ? null : documento.Trim()[..Math.Min(documento.Trim().Length, 50)];

    private async Task<Guid> MovimentacaoDaLiquidacaoAsync(
        System.Linq.Expressions.Expression<Func<Domain.Financeiro.MovimentacaoFinanceira, bool>> daConta,
        CancellationToken cancellationToken) =>
        await dbContext.MovimentacoesFinanceiras.AsNoTracking()
            .Where(daConta)
            .Select(m => (Guid?)m.Id)
            .SingleOrDefaultAsync(cancellationToken)
        ?? throw Erro("A forma de pagamento escolhida não gerou a liquidação na conta do extrato.");

    private static async Task ValidarAsync<T>(IValidator<T> validador, T request, CancellationToken cancellationToken)
    {
        var resultado = await validador.ValidateAsync(request, cancellationToken);
        if (resultado.IsValid) return;

        throw new ApplicationValidationException(
            "Um ou mais campos são inválidos.",
            resultado.Errors
                .GroupBy(e => e.PropertyName)
                .ToDictionary(g => g.Key, g => g.Select(e => e.ErrorMessage).Distinct().ToArray()));
    }

    private static ApplicationValidationException Erro(string mensagem) =>
        ValidationExceptionFactory.Create("Conciliacao", mensagem);
}
