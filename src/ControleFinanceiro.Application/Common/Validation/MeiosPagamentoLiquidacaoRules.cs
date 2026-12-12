using ControleFinanceiro.Contracts.Financeiro.Common;
using FluentValidation;

namespace ControleFinanceiro.Application.Common.Validation;

/// <summary>
/// Regras do campo opcional <c>MeiosPagamento</c> das liquidações. Lista ausente ou vazia mantém o
/// contrato antigo (uma movimentação na conta bancária informada no topo do request).
/// </summary>
internal static class MeiosPagamentoLiquidacaoRules
{
    internal const string Campo = "MeiosPagamento";

    internal static void Aplicar<T>(
        AbstractValidator<T> validator,
        Func<T, IReadOnlyCollection<MeioPagamentoLiquidacaoRequest>?> meios,
        Func<T, decimal> valorLiquidacao,
        Func<T, Guid> contaBancariaId)
    {
        validator.RuleFor(x => x)
            .Custom((request, context) =>
            {
                var itens = meios(request);
                if (itens is null || itens.Count == 0)
                {
                    return;
                }

                if (itens.Any(x => x is null || x.ContaBancariaId == Guid.Empty))
                {
                    context.AddFailure(Campo, "Conta bancária é obrigatória em cada meio de pagamento.");
                    return;
                }

                if (itens.Any(x => x.Valor <= 0 || decimal.Round(x.Valor, 2) != x.Valor))
                {
                    context.AddFailure(Campo, "O valor de cada meio de pagamento deve ser maior que zero e ter no máximo 2 casas decimais.");
                    return;
                }

                if (itens.Sum(x => x.Valor) != valorLiquidacao(request))
                {
                    context.AddFailure(Campo, "A soma dos meios de pagamento deve ser igual ao valor da liquidação.");
                }

                if (itens.All(x => x.ContaBancariaId != contaBancariaId(request)))
                {
                    context.AddFailure(Campo, "A conta bancária da liquidação deve ser uma das contas dos meios de pagamento.");
                }
            });
    }
}
