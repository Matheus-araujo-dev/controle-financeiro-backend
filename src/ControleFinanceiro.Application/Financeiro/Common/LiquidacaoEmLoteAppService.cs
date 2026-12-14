using ControleFinanceiro.Application.Common.Exceptions;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.Common.Validation;
using ControleFinanceiro.Application.Financeiro.ContasPagar;
using ControleFinanceiro.Application.Financeiro.ContasReceber;
using ControleFinanceiro.Contracts.Financeiro.Common;
using ControleFinanceiro.Contracts.Financeiro.ContasPagar;
using ControleFinanceiro.Contracts.Financeiro.ContasReceber;
using FluentValidation;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Application.Financeiro.Common;

public sealed class LiquidarContasLoteValidator : DomainValidator<LiquidarContasLoteRequest>
{
    public LiquidarContasLoteValidator()
    {
        RuleFor(x => x.Ids)
            .NotEmpty().WithMessage("Informe ao menos uma conta.")
            .Must(ids => ids is null || ids.Count <= LiquidacaoEmLoteAppService.MaximoPorLote)
            .WithMessage($"O lote aceita no máximo {LiquidacaoEmLoteAppService.MaximoPorLote} contas.")
            .Must(ids => ids is null || ids.All(id => id != Guid.Empty))
            .WithMessage("Há conta sem identificador no lote.");
        RuleFor(x => x.ContaBancariaId).NotEmpty().WithMessage("Conta bancária é obrigatória.");
        RuleFor(x => x.DataLiquidacao).NotEmpty().WithMessage("Data de liquidação é obrigatória.");
    }
}

/// <summary>
/// Liquida várias contas numa chamada (a tela fazia uma requisição por conta). Reaproveita a
/// liquidação individual: mesmas regras, mesma atomicidade por conta. O resultado diz, conta a
/// conta, o que foi pago e o que falhou — nada é desfeito por causa de outra conta do lote.
/// </summary>
public sealed class LiquidacaoEmLoteAppService(
    ContaPagarAppService contasPagar,
    ContaReceberAppService contasReceber,
    IAppDbContext dbContext)
{
    public const int MaximoPorLote = 100;

    public Task<LiquidacaoLoteResponse> LiquidarContasPagarAsync(
        LiquidarContasLoteRequest request, CancellationToken cancellationToken) =>
        ExecutarAsync(request, async id =>
        {
            var conta = await contasPagar.ObterPorIdAsync(id, cancellationToken);
            if (conta is null)
            {
                return null;
            }

            var saldo = conta.ValorLiquido - (conta.ValorPago ?? 0m);
            var liquidada = await contasPagar.LiquidarAsync(
                id,
                new LiquidarContaPagarRequest(saldo, request.DataLiquidacao, request.ContaBancariaId, request.FormaPagamentoId),
                cancellationToken);
            return liquidada is null ? null : (liquidada.StatusCodigo, saldo);
        }, cancellationToken);

    public Task<LiquidacaoLoteResponse> LiquidarContasReceberAsync(
        LiquidarContasLoteRequest request, CancellationToken cancellationToken) =>
        ExecutarAsync(request, async id =>
        {
            var conta = await contasReceber.ObterPorIdAsync(id, cancellationToken);
            if (conta is null)
            {
                return null;
            }

            var saldo = conta.ValorLiquido - (conta.ValorPago ?? 0m);
            var liquidada = await contasReceber.LiquidarAsync(
                id,
                new LiquidarContaReceberRequest(saldo, request.DataLiquidacao, request.ContaBancariaId, request.FormaPagamentoId),
                cancellationToken);
            return liquidada is null ? null : (liquidada.StatusCodigo, saldo);
        }, cancellationToken);

    private async Task<LiquidacaoLoteResponse> ExecutarAsync(
        LiquidarContasLoteRequest request,
        Func<Guid, Task<(string StatusCodigo, decimal Valor)?>> liquidar,
        CancellationToken cancellationToken)
    {
        var itens = new List<LiquidacaoLoteItemResponse>();
        foreach (var id in request.Ids.Distinct())
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var resultado = await liquidar(id);
                itens.Add(resultado is { } ok
                    ? new LiquidacaoLoteItemResponse(id, true, ok.StatusCodigo, ok.Valor, null)
                    : new LiquidacaoLoteItemResponse(id, false, null, null, "Conta não encontrada."));
            }
            catch (Exception ex) when (MensagemDeNegocio(ex) is { } mensagem)
            {
                itens.Add(new LiquidacaoLoteItemResponse(id, false, null, null, mensagem));
            }

            // O que ficou rastreado de uma conta (inclusive de uma falha) não vaza para a próxima.
            dbContext.LimparChangeTracker();
        }

        var liquidadas = itens.Count(i => i.Sucesso);
        return new LiquidacaoLoteResponse(itens.Count, liquidadas, itens.Count - liquidadas, itens);
    }

    /// <summary>Falhas que são do item (regra de negócio, validação, concorrência); o resto é erro do servidor.</summary>
    private static string? MensagemDeNegocio(Exception ex) => ex switch
    {
        ApplicationValidationException validacao =>
            validacao.Errors.SelectMany(e => e.Value).FirstOrDefault() ?? validacao.Message,
        DbUpdateConcurrencyException => "A conta foi alterada por outra operação. Recarregue e tente de novo.",
        InvalidOperationException or ArgumentException or KeyNotFoundException => ex.Message,
        _ => null
    };
}
