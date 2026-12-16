using ControleFinanceiro.Contracts.Financeiro.Faturas;
using ControleFinanceiro.Contracts.Financeiro.Planos;
using ControleFinanceiro.Contracts.Financeiro.Transferencias;
using FluentValidation;

namespace ControleFinanceiro.Application.Common.Validation;

// R2-BE-09: tamanhos iguais aos das colunas (HasMaxLength). Sem isto o texto longo só era barrado
// pelo banco. Para os demais requests o middleware converte o erro do banco (22001) em 400.

public class CriarTransferenciaValidator : DomainValidator<CriarTransferenciaRequest>
{
    public CriarTransferenciaValidator()
    {
        RuleFor(x => x.Descricao)
            .MaximumLength(500)
            .WithMessage("Descrição deve ter no máximo 500 caracteres.");
    }
}

public class EditarTransferenciaValidator : DomainValidator<ControleFinanceiro.Contracts.Financeiro.Movimentacoes.EditarTransferenciaRequest>
{
    public EditarTransferenciaValidator()
    {
        RuleFor(x => x.Observacao)
            .MaximumLength(500)
            .WithMessage("Observação deve ter no máximo 500 caracteres.");
    }
}

public class PagarFaturaValidator : DomainValidator<PagarFaturaRequest>
{
    public PagarFaturaValidator()
    {
        RuleFor(x => x.Observacao)
            .MaximumLength(1000)
            .WithMessage("Observação deve ter no máximo 1000 caracteres.");
    }
}

public class CriarPlanoValidator : DomainValidator<CriarPlanoRequest>
{
    public CriarPlanoValidator()
    {
        RuleFor(x => x.Nome).MaximumLength(200).WithMessage("Nome deve ter no máximo 200 caracteres.");
        RuleFor(x => x.Descricao).MaximumLength(500).WithMessage("Descrição deve ter no máximo 500 caracteres.");
    }
}

public class AtualizarPlanoValidator : DomainValidator<AtualizarPlanoRequest>
{
    public AtualizarPlanoValidator()
    {
        RuleFor(x => x.Nome).MaximumLength(200).WithMessage("Nome deve ter no máximo 200 caracteres.");
        RuleFor(x => x.Descricao).MaximumLength(500).WithMessage("Descrição deve ter no máximo 500 caracteres.");
    }
}
