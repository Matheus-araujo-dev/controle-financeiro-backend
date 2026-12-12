namespace ControleFinanceiro.Domain.Financeiro;

/// <summary>
/// Cálculos monetários compartilhados entre <see cref="ContaPagar"/> e <see cref="ContaReceber"/>.
/// Centraliza a regra de arredondamento (2 casas, <see cref="MidpointRounding.AwayFromZero"/>)
/// para garantir consistência entre as duas entidades financeiras.
/// </summary>
public static class CalculoFinanceiro
{
    /// <summary>Arredondamento monetário único: 2 casas, <see cref="MidpointRounding.AwayFromZero"/>.</summary>
    public static decimal Arredondar(decimal valor)
        => decimal.Round(valor, 2, MidpointRounding.AwayFromZero);

    /// <summary>
    /// Valor líquido = original − desconto + juros + multa, calculado com os componentes já
    /// arredondados (os mesmos valores que a conta guarda), para que o líquido sempre feche com eles.
    /// </summary>
    public static decimal ValorLiquido(decimal valorOriginal, decimal valorDesconto, decimal valorJuros, decimal valorMulta)
        => Arredondar(Arredondar(valorOriginal) - Arredondar(valorDesconto) + Arredondar(valorJuros) + Arredondar(valorMulta));
}
