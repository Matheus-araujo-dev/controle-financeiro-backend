using System.Text.RegularExpressions;

namespace ControleFinanceiro.Domain.Financeiro;

/// <summary>
/// Regras comuns a <see cref="ContaPagar"/> e <see cref="ContaReceber"/> (CC-02/ARQ-03):
/// a máquina de estados da liquidação, a validação dos rateios e a descrição das
/// parcelas ficam num lugar só, para que uma correção valha para os dois agregados.
/// </summary>
internal static class ContaFinanceiraRegras
{
    // Só o marcador de parcela no fim da descrição ("Curso 2/3"); números no meio
    // do texto ("Ingresso show 10/12") são parte da descrição e não são removidos.
    private static readonly Regex MarcadorParcelaFinalRegex = new(
        @"\s*(?<!\d)(?<atual>\d{1,3})\s*/\s*(?<total>\d{1,3})\s*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static void GarantirPodeLiquidar(Guid statusAtual)
    {
        if (statusAtual == StatusConta.CanceladaId)
            throw new InvalidOperationException("Conta cancelada não pode ser liquidada.");

        if (statusAtual == StatusConta.LiquidadaId)
            throw new InvalidOperationException("Conta já está liquidada.");
    }

    /// <summary>Devolve false quando a conta já está cancelada (cancelar de novo não muda nada).</summary>
    public static bool GarantirPodeCancelar(Guid statusAtual)
    {
        if (statusAtual == StatusConta.LiquidadaId)
            throw new InvalidOperationException("Conta liquidada não pode ser cancelada.");

        if (statusAtual == StatusConta.ParcialId)
            throw new InvalidOperationException("Conta com pagamento parcial não pode ser cancelada; cancele apenas o valor restante.");

        return statusAtual != StatusConta.CanceladaId;
    }

    public static void GarantirPodeEstornar(Guid statusAtual)
    {
        if (statusAtual != StatusConta.LiquidadaId && statusAtual != StatusConta.ParcialId)
            throw new InvalidOperationException("Apenas contas liquidadas ou com pagamento parcial podem ser estornadas.");
    }

    public static void GarantirEditavel(Guid statusAtual)
    {
        if (statusAtual == StatusConta.LiquidadaId || statusAtual == StatusConta.CanceladaId)
            throw new InvalidOperationException("Não é permitido editar contas liquidadas ou canceladas.");
    }

    public static void ValidarRateios(IReadOnlyCollection<RateioPlano> rateios, decimal valorLiquido)
    {
        if (rateios.Count == 0)
            throw new ArgumentException("Ao menos um rateio é obrigatório.", nameof(rateios));

        if (rateios.Sum(x => x.Valor) != valorLiquido)
            throw new ArgumentException("A soma dos rateios deve fechar exatamente o valor líquido.", nameof(rateios));
    }

    /// <summary>
    /// Troca o marcador de parcela do fim da descrição pelo da parcela atual. Só remove o
    /// marcador existente quando ele é da mesma série (total igual à quantidade de parcelas).
    /// </summary>
    public static string AjustarDescricaoParcela(string descricao, int numeroParcela, int quantidadeParcelas)
    {
        if (string.IsNullOrWhiteSpace(descricao))
            return descricao;

        var semMarcador = descricao.Trim();
        var marcador = MarcadorParcelaFinalRegex.Match(semMarcador);
        if (marcador.Success
            && int.Parse(marcador.Groups["total"].Value, System.Globalization.CultureInfo.InvariantCulture) == quantidadeParcelas
            && marcador.Index > 0)
        {
            semMarcador = semMarcador[..marcador.Index].TrimEnd();
        }

        return $"{semMarcador} {numeroParcela}/{quantidadeParcelas}";
    }

    public static bool VencimentoEmMesFuturo(DateOnly dataVencimento, DateOnly dataAtual) =>
        dataVencimento.Year > dataAtual.Year
        || (dataVencimento.Year == dataAtual.Year && dataVencimento.Month > dataAtual.Month);
}
