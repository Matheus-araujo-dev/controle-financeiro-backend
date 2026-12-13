using ControleFinanceiro.Contracts.Dashboard;
using FluentValidation;

namespace ControleFinanceiro.Application.Common.Validation;

/// <summary>CC-10: fora de 2..12 meses o pedido é rejeitado em vez de ajustado em silêncio.</summary>
public class DashboardComparativoMensalQueryValidator : DomainValidator<DashboardComparativoMensalQueryRequest>
{
    public const int MinimoMeses = 2;
    public const int MaximoMeses = 12;

    public DashboardComparativoMensalQueryValidator()
    {
        RuleFor(x => x.Meses)
            .InclusiveBetween(MinimoMeses, MaximoMeses)
            .WithMessage($"Meses deve ficar entre {MinimoMeses} e {MaximoMeses}.");
    }
}
