namespace ControleFinanceiro.Domain.Financeiro;

public static class ParcelamentoHelper
{
    public static IReadOnlyCollection<decimal> Distribuir(decimal valorTotal, int quantidadeParcelas)
    {
        if (quantidadeParcelas < 1)
        {
            throw new ArgumentException("Quantidade de parcelas deve ser maior que zero.", nameof(quantidadeParcelas));
        }

        var totalEmCentavos = decimal.ToInt64(decimal.Round(valorTotal * 100m, 0, MidpointRounding.AwayFromZero));
        var baseEmCentavos = totalEmCentavos / quantidadeParcelas;
        var restanteEmCentavos = totalEmCentavos % quantidadeParcelas;
        var valores = new decimal[quantidadeParcelas];

        // O resto é espalhado um centavo por parcela, nas últimas (100,00 em 3x => 33,33; 33,33; 33,34),
        // em vez de ir todo para a última parcela.
        var parcelasComCentavoExtra = Math.Abs(restanteEmCentavos);
        var sinal = Math.Sign(restanteEmCentavos);
        for (var index = 0; index < quantidadeParcelas; index++)
        {
            var recebeExtra = index >= quantidadeParcelas - parcelasComCentavoExtra;
            var centavos = baseEmCentavos + (recebeExtra ? sinal : 0);
            valores[index] = centavos / 100m;
        }

        return valores;
    }

    public static IReadOnlyCollection<RateioPlano> DistribuirRateios(
        IReadOnlyCollection<RateioPlano> rateiosOriginais,
        decimal valorParcela,
        decimal valorTotal)
    {
        // CreateSigned: crédito parcelado no cartão tem parcela e rateios negativos.
        if (rateiosOriginais.Count == 1)
        {
            return [RateioPlano.CreateSigned(rateiosOriginais.Single().ContaGerencialId, valorParcela)];
        }

        var planos = new List<RateioPlano>(rateiosOriginais.Count);
        decimal acumulado = 0;

        foreach (var rateio in rateiosOriginais.Take(rateiosOriginais.Count - 1))
        {
            var valorDistribuido = valorTotal == 0
                ? 0m
                : CalculoFinanceiro.Arredondar(valorParcela * (rateio.Valor / valorTotal));

            acumulado += valorDistribuido;
            // Rateio pequeno demais para a parcela (0,01 dividido em 3x) fica fora dela.
            if (valorDistribuido != 0)
            {
                planos.Add(RateioPlano.CreateSigned(rateio.ContaGerencialId, valorDistribuido));
            }
        }

        var ultimo = rateiosOriginais.Last();
        var restante = valorParcela - acumulado;
        if (restante != 0)
        {
            planos.Add(RateioPlano.CreateSigned(ultimo.ContaGerencialId, restante));
        }

        return planos;
    }
}
