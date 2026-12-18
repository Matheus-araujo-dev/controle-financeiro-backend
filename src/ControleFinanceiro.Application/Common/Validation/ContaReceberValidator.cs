using ControleFinanceiro.Contracts.Financeiro.ContasReceber;
using FluentValidation;

namespace ControleFinanceiro.Application.Common.Validation;

public class CreateContaReceberValidator : DomainValidator<CriarContaReceberRequest>
{
    public CreateContaReceberValidator()
    {
        RuleFor(x => x.NumeroDocumento)
            .MaximumLength(Financeiro.Common.RegrasLancamentoConta.TamanhoMaximoNumeroDocumento)
            .WithMessage(Financeiro.Common.RegrasLancamentoConta.MensagemNumeroDocumento);

        RuleFor(x => x.PagadorId)
            .NotEmpty()
            .WithMessage("Pagador é obrigatório.");

        RuleFor(x => x.DataVencimento)
            .NotEmpty()
            .WithMessage("Data de vencimento é obrigatória.");

        RuleFor(x => x.FormaPagamentoId)
            .NotEmpty()
            .WithMessage("Forma de pagamento é obrigatória.");

        RuleFor(x => x.ValorOriginal)
            .GreaterThan(0)
            .WithMessage("Valor original deve ser maior que zero.")
            .PrecisionScale(18, 2, true)
            .WithMessage("Valor original deve ter no máximo 18 dígitos e 2 casas decimais.");

        RuleFor(x => x.ValorDesconto)
            .GreaterThanOrEqualTo(0)
            .WithMessage(Financeiro.Common.RegrasLancamentoConta.MensagemDesconto);

        RuleFor(x => x.ValorJuros)
            .GreaterThanOrEqualTo(0)
            .WithMessage(Financeiro.Common.RegrasLancamentoConta.MensagemJuros);

        RuleFor(x => x.ValorMulta)
            .GreaterThanOrEqualTo(0)
            .WithMessage(Financeiro.Common.RegrasLancamentoConta.MensagemMulta);

        RuleFor(x => x.QuantidadeParcelas)
            .InclusiveBetween(1, Financeiro.Common.RegrasLancamentoConta.MaximoParcelas)
            .WithMessage(Financeiro.Common.RegrasLancamentoConta.MensagemParcelas);

        RuleFor(x => x.Descricao)
            .NotEmpty()
            .WithMessage("Descrição é obrigatória.")
            .MaximumLength(Financeiro.Common.RegrasLancamentoConta.TamanhoMaximoDescricao)
            .WithMessage(Financeiro.Common.RegrasLancamentoConta.MensagemDescricao);

        RuleFor(x => x.Observacao)
            .MaximumLength(Financeiro.Common.RegrasLancamentoConta.TamanhoMaximoObservacao)
            .WithMessage(Financeiro.Common.RegrasLancamentoConta.MensagemObservacao);

        RuleFor(x => x.Rateios)
            .NotEmpty()
            .WithMessage("Ao menos um rateio é obrigatório.");

        RuleForEach(x => x.Rateios).SetValidator(new RateioRequestValidator());

        RuleFor(x => x)
            .Must((request) => ValidateRateiosSum(request))
            .WithMessage("A soma dos rateios deve fechar exatamente o valor líquido.");
    }

    private static bool ValidateRateiosSum(CriarContaReceberRequest request)
    {
        if (request.Rateios == null || request.Rateios.Count == 0)
            return false;

        var valorLiquido = request.ValorOriginal - request.ValorDesconto + request.ValorJuros + request.ValorMulta;
        var somaRateios = request.Rateios.Sum(r => r.Valor);
        
        return Math.Round(somaRateios, 2) == Math.Round(valorLiquido, 2);
    }
}

public class UpdateContaReceberValidator : DomainValidator<AtualizarContaReceberRequest>
{
    public UpdateContaReceberValidator()
    {
        // O id vem da rota (o corpo do PUT não traz "id"); exigir aqui rejeitaria toda edição.

        RuleFor(x => x.NumeroDocumento)
            .MaximumLength(Financeiro.Common.RegrasLancamentoConta.TamanhoMaximoNumeroDocumento)
            .WithMessage(Financeiro.Common.RegrasLancamentoConta.MensagemNumeroDocumento);

        RuleFor(x => x.PagadorId)
            .NotEmpty()
            .WithMessage("Pagador é obrigatório.");

        RuleFor(x => x.DataVencimento)
            .NotEmpty()
            .WithMessage("Data de vencimento é obrigatória.");

        RuleFor(x => x.FormaPagamentoId)
            .NotEmpty()
            .WithMessage("Forma de pagamento é obrigatória.");

        RuleFor(x => x.ValorOriginal)
            .GreaterThan(0)
            .WithMessage("Valor original deve ser maior que zero.");

        RuleFor(x => x.ValorDesconto)
            .GreaterThanOrEqualTo(0)
            .WithMessage(Financeiro.Common.RegrasLancamentoConta.MensagemDesconto);

        RuleFor(x => x.ValorJuros)
            .GreaterThanOrEqualTo(0)
            .WithMessage(Financeiro.Common.RegrasLancamentoConta.MensagemJuros);

        RuleFor(x => x.ValorMulta)
            .GreaterThanOrEqualTo(0)
            .WithMessage(Financeiro.Common.RegrasLancamentoConta.MensagemMulta);

        RuleFor(x => x.QuantidadeParcelas)
            .GreaterThanOrEqualTo(1) // teto: a quantidade que a conta já tem (no serviço); 120 é só na criação
            .WithMessage(Financeiro.Common.RegrasLancamentoConta.MensagemParcelas);

        RuleFor(x => x.Descricao)
            .NotEmpty()
            .WithMessage("Descrição é obrigatória.")
            .MaximumLength(Financeiro.Common.RegrasLancamentoConta.TamanhoMaximoDescricao)
            .WithMessage(Financeiro.Common.RegrasLancamentoConta.MensagemDescricao);

        RuleFor(x => x.Observacao)
            .MaximumLength(Financeiro.Common.RegrasLancamentoConta.TamanhoMaximoObservacao)
            .WithMessage(Financeiro.Common.RegrasLancamentoConta.MensagemObservacao);

        RuleFor(x => x.Rateios)
            .NotEmpty()
            .WithMessage("Ao menos um rateio é obrigatório.");

        RuleForEach(x => x.Rateios).SetValidator(new RateioRequestValidator());
    }
}

public class LiquidarContaReceberValidator : DomainValidator<LiquidarContaReceberRequest>
{
    public LiquidarContaReceberValidator()
    {
        RuleFor(x => x.ValorLiquidacao)
            .GreaterThan(0)
            .WithMessage("Valor da liquidação deve ser maior que zero.")
            .PrecisionScale(18, 2, true)
            .WithMessage("Valor da liquidação deve ter no máximo 18 dígitos e 2 casas decimais.");

        RuleFor(x => x.DataLiquidacao)
            .NotEmpty()
            .WithMessage("Data de liquidação é obrigatória.");

        RuleFor(x => x.ContaBancariaId)
            .NotEmpty()
            .WithMessage("Conta bancária é obrigatória.");

        MeiosPagamentoLiquidacaoRules.Aplicar(this, x => x.MeiosPagamento, x => x.ValorLiquidacao, x => x.ContaBancariaId);
    }
}
