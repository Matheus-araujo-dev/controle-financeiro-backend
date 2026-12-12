namespace ControleFinanceiro.Domain.Financeiro;

public static class FaturaCartaoCompetencia
{
    public static Resultado Calcular(DateOnly dataCompra, int diaFechamento, int diaVencimento)
    {
        if (diaFechamento < 1 || diaFechamento > 31)
        {
            throw new ArgumentOutOfRangeException(nameof(diaFechamento), "Dia de fechamento deve ficar entre 1 e 31.");
        }

        if (diaVencimento < 1 || diaVencimento > 31)
        {
            throw new ArgumentOutOfRangeException(nameof(diaVencimento), "Dia de vencimento deve ficar entre 1 e 31.");
        }

        // Regra de fechamento: compras ANTES do dia de fechamento entram na fatura
        // corrente; compras no dia de fechamento em diante entram na próxima.
        // Ex.: fecha dia 10 → compra dia 09 entra na fatura do mês; compra dia 10 vai para a próxima.
        var competenciaBase = new DateOnly(dataCompra.Year, dataCompra.Month, 1);
        if (dataCompra.Day >= diaFechamento)
        {
            competenciaBase = competenciaBase.AddMonths(1);
        }

        return MontarResultado(competenciaBase, diaFechamento, diaVencimento);
    }

    /// <summary>
    /// Competência da parcela <paramref name="indiceParcela"/> (0 = primeira) de uma compra parcelada.
    /// A competência é calculada uma única vez, pela data da compra, e os meses são somados a ela:
    /// somar meses à data da compra trunca o dia em mês curto (30/01 → 28/02) e a data truncada pode
    /// cair antes do fechamento, repetindo uma fatura e pulando a seguinte.
    /// </summary>
    public static Resultado CalcularParcela(DateOnly dataCompra, int diaFechamento, int diaVencimento, int indiceParcela)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(indiceParcela);

        var primeira = Calcular(dataCompra, diaFechamento, diaVencimento);
        if (indiceParcela == 0)
        {
            return primeira;
        }

        var competenciaBase = new DateOnly(primeira.DataFechamento.Year, primeira.DataFechamento.Month, 1)
            .AddMonths(indiceParcela);
        return MontarResultado(competenciaBase, diaFechamento, diaVencimento);
    }

    /// <summary>
    /// Vencimento da fatura <paramref name="meses"/> meses depois de <paramref name="vencimentoBase"/>.
    /// Quando a base está no dia de vencimento do cartão (ou no último dia do mês porque o dia não
    /// existe nele), o dia do cartão é restaurado nos meses seguintes: 28/02 de um cartão que vence
    /// dia 31 vira 31/03, não 28/03. Se a base usa outro dia (vencimento informado manualmente ou
    /// lido do PDF), o dia informado é mantido.
    /// </summary>
    public static DateOnly AvancarVencimento(DateOnly vencimentoBase, int meses, int diaVencimento)
    {
        var alvo = vencimentoBase.AddMonths(meses);
        if (diaVencimento < 1 || diaVencimento > 31)
        {
            return alvo;
        }

        var baseNoDiaDoCartao = vencimentoBase == CriarDataSegura(vencimentoBase.Year, vencimentoBase.Month, diaVencimento);
        return baseNoDiaDoCartao ? CriarDataSegura(alvo.Year, alvo.Month, diaVencimento) : alvo;
    }

    private static Resultado MontarResultado(DateOnly competenciaBase, int diaFechamento, int diaVencimento)
    {
        var dataFechamento = CriarDataSegura(competenciaBase.Year, competenciaBase.Month, diaFechamento);
        var dataVencimento = CriarDataSegura(competenciaBase.Year, competenciaBase.Month, diaVencimento);

        if (dataVencimento <= dataFechamento)
        {
            var proximoMes = competenciaBase.AddMonths(1);
            dataVencimento = CriarDataSegura(proximoMes.Year, proximoMes.Month, diaVencimento);
        }

        return new Resultado(
            $"{competenciaBase.Year:D4}-{competenciaBase.Month:D2}",
            dataFechamento,
            dataVencimento);
    }

    public static Resultado CalcularPorDataVencimento(DateOnly dataVencimento, int diaFechamento, int diaVencimento)
    {
        if (diaFechamento < 1 || diaFechamento > 31)
        {
            throw new ArgumentOutOfRangeException(nameof(diaFechamento), "Dia de fechamento deve ficar entre 1 e 31.");
        }

        if (diaVencimento < 1 || diaVencimento > 31)
        {
            throw new ArgumentOutOfRangeException(nameof(diaVencimento), "Dia de vencimento deve ficar entre 1 e 31.");
        }

        var competenciaBase = new DateOnly(dataVencimento.Year, dataVencimento.Month, 1);
        if (diaVencimento <= diaFechamento)
        {
            competenciaBase = competenciaBase.AddMonths(-1);
        }

        var dataFechamento = CriarDataSegura(competenciaBase.Year, competenciaBase.Month, diaFechamento);

        return new Resultado(
            $"{competenciaBase.Year:D4}-{competenciaBase.Month:D2}",
            dataFechamento,
            dataVencimento);
    }

    /// <summary>
    /// Intervalo de vencimentos cujos itens pertencem à <paramref name="competencia"/> pela regra de
    /// <see cref="CalcularPorDataVencimento"/>: a competência depende só do mês do vencimento, então os
    /// itens de uma fatura são as compras do cartão com vencimento dentro de um único mês.
    /// </summary>
    public static (DateOnly Inicio, DateOnly Fim) IntervaloDeVencimentos(string competencia, int diaFechamento, int diaVencimento)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(competencia);
        var mes = DateOnly.ParseExact(competencia.Trim() + "-01", "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        if (diaVencimento <= diaFechamento)
        {
            mes = mes.AddMonths(1);
        }

        return (mes, mes.AddMonths(1).AddDays(-1));
    }

    private static DateOnly CriarDataSegura(int ano, int mes, int dia)
    {
        return new DateOnly(ano, mes, Math.Min(dia, DateTime.DaysInMonth(ano, mes)));
    }

    public sealed record Resultado(string Competencia, DateOnly DataFechamento, DateOnly DataVencimento);
}
