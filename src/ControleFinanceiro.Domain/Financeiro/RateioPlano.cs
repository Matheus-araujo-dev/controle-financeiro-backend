namespace ControleFinanceiro.Domain.Financeiro;

/// <summary>
/// Valor de um rateio por conta gerencial. Só é criado pelas fábricas (<see cref="Create"/> e
/// <see cref="CreateSigned"/>), que validam e arredondam o valor.
/// </summary>
public sealed record RateioPlano
{
    private RateioPlano(Guid contaGerencialId, decimal valor)
    {
        ContaGerencialId = contaGerencialId;
        Valor = valor;
    }

    public Guid ContaGerencialId { get; }

    public decimal Valor { get; }

    public static RateioPlano Create(Guid contaGerencialId, decimal valor)
    {
        if (contaGerencialId == Guid.Empty)
        {
            throw new ArgumentException("Conta gerencial e obrigatoria.", nameof(contaGerencialId));
        }

        if (valor <= 0)
        {
            throw new ArgumentException("Valor do rateio deve ser maior que zero.", nameof(valor));
        }

        return new RateioPlano(contaGerencialId, decimal.Round(valor, 2, MidpointRounding.AwayFromZero));
    }

    public static RateioPlano CreateSigned(Guid contaGerencialId, decimal valor)
    {
        if (contaGerencialId == Guid.Empty)
        {
            throw new ArgumentException("Conta gerencial e obrigatoria.", nameof(contaGerencialId));
        }

        if (valor == 0)
        {
            throw new ArgumentException("Valor do rateio deve ser diferente de zero.", nameof(valor));
        }

        return new RateioPlano(contaGerencialId, decimal.Round(valor, 2, MidpointRounding.AwayFromZero));
    }
}
