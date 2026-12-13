using ControleFinanceiro.Contracts.Conciliacao;
using FluentValidation;

namespace ControleFinanceiro.Application.Common.Validation;

/// <summary>UX-W-22: formato do pedido; valor, conta e pessoas são conferidos pela criação da conta.</summary>
public class CriarLancamentoItemExtratoValidator : DomainValidator<CriarLancamentoItemExtratoRequest>
{
    public CriarLancamentoItemExtratoValidator()
    {
        RuleFor(x => x.Descricao)
            .NotEmpty().WithMessage("Descrição é obrigatória.")
            .MaximumLength(200).WithMessage("Descrição deve ter no máximo 200 caracteres.");

        RuleFor(x => x.Observacao)
            .MaximumLength(500).WithMessage("Observação deve ter no máximo 500 caracteres.");

        RuleFor(x => x.ContraparteId)
            .NotEmpty().WithMessage("Informe quem recebe (débito) ou quem paga (crédito).");

        RuleFor(x => x.FormaPagamentoId)
            .NotEmpty().WithMessage("Forma de pagamento é obrigatória.");

        RuleFor(x => x.Rateios)
            .NotEmpty().WithMessage("Ao menos um rateio é obrigatório.");

        RuleForEach(x => x.Rateios).SetValidator(new RateioRequestValidator());
    }
}
