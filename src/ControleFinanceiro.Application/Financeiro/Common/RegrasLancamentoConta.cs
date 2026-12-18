using ControleFinanceiro.Application.Common.Exceptions;

namespace ControleFinanceiro.Application.Financeiro.Common;

/// <summary>
/// Regras de entrada comuns a contas a pagar e a receber, aplicadas no serviço compartilhado: valem
/// igual para a tela, a API e o MCP. Os limites de texto são os das colunas do banco.
/// </summary>
public static class RegrasLancamentoConta
{
    public const int TamanhoMaximoDescricao = 200;
    public const int TamanhoMaximoObservacao = 1000;
    public const int TamanhoMaximoNumeroDocumento = 80;
    public const int MaximoParcelas = 120;

    public static readonly string MensagemDescricao = $"Descrição deve ter no máximo {TamanhoMaximoDescricao} caracteres.";
    public static readonly string MensagemObservacao = $"Observação deve ter no máximo {TamanhoMaximoObservacao} caracteres.";
    public static readonly string MensagemNumeroDocumento = $"Número do documento deve ter no máximo {TamanhoMaximoNumeroDocumento} caracteres.";
    public static readonly string MensagemParcelas = $"Quantidade de parcelas deve estar entre 1 e {MaximoParcelas}.";
    public const string MensagemDesconto = "Desconto não pode ser negativo.";
    public const string MensagemJuros = "Juros não podem ser negativos.";
    public const string MensagemMulta = "Multa não pode ser negativa.";
    public const string MensagemPagamentoFuturo = "A data do pagamento não pode ser futura.";
    public const string MensagemRecebimentoFuturo = "A data do recebimento não pode ser futura.";

    public static string MensagemDataFutura(bool receber) => receber ? MensagemRecebimentoFuturo : MensagemPagamentoFuturo;

    /// <summary>
    /// Confere textos, componentes, parcelas e a data de liquidação (só ela: vencimento futuro é permitido).
    /// Lança 400 com todos os campos inválidos.
    /// </summary>
    public static void Garantir(
        string? numeroDocumento, string? descricao, string? observacao,
        decimal desconto, decimal juros, decimal multa, int parcelas,
        DateOnly? dataLiquidacao, DateOnly hoje, bool receber)
        => Garantir(numeroDocumento, descricao, observacao, desconto, juros, multa, parcelas, dataLiquidacao, hoje, receber,
            maximoParcelas: MaximoParcelas, descricaoAtual: null);

    /// <summary>
    /// Versão da edição: <paramref name="maximoParcelas"/> é a quantidade que a conta já tem quando
    /// passa de 120 (conta antiga continua editável; o teto de 120 vale só na criação) e uma
    /// descrição igual a <paramref name="descricaoAtual"/> não é reavaliada.
    /// </summary>
    public static void Garantir(
        string? numeroDocumento, string? descricao, string? observacao,
        decimal desconto, decimal juros, decimal multa, int parcelas,
        DateOnly? dataLiquidacao, DateOnly hoje, bool receber,
        int maximoParcelas, string? descricaoAtual)
    {
        var erros = new Dictionary<string, string[]>();
        if (numeroDocumento is { Length: > TamanhoMaximoNumeroDocumento }) erros["NumeroDocumento"] = [MensagemNumeroDocumento];
        if (descricao is not null && !string.Equals(descricao, descricaoAtual, StringComparison.Ordinal)
            && ErroDescricao(descricao, parcelas) is { } erroDescricao)
            erros["Descricao"] = [erroDescricao];
        if (observacao is { Length: > TamanhoMaximoObservacao }) erros["Observacao"] = [MensagemObservacao];
        if (desconto < 0) erros["ValorDesconto"] = [MensagemDesconto];
        if (juros < 0) erros["ValorJuros"] = [MensagemJuros];
        if (multa < 0) erros["ValorMulta"] = [MensagemMulta];
        if (parcelas < 1 || parcelas > Math.Max(MaximoParcelas, maximoParcelas)) erros["QuantidadeParcelas"] = [MensagemParcelas];
        if (dataLiquidacao is { } data && data > hoje) erros["DataLiquidacao"] = [MensagemDataFutura(receber)];
        if (erros.Count > 0)
            throw new ApplicationValidationException(string.Join(" ", erros.Values.SelectMany(x => x)), erros);
    }

    /// <summary>
    /// Regra única do tamanho da descrição (criação, edição e prévia do MCP). Parcelada, cada parcela
    /// recebe o marcador " n/N" no fim; o marcador da mesma série que já venha na descrição (edição de
    /// uma parcela) é descontado, para não ser contado duas vezes.
    /// </summary>
    public static string? ErroDescricao(string descricao, int parcelas)
    {
        if (descricao.Length > TamanhoMaximoDescricao) return MensagemDescricao;
        if (parcelas <= 1) return null;
        var maximo = TamanhoMaximoDescricao - $" {parcelas}/{parcelas}".Length;
        var final = ControleFinanceiro.Domain.Financeiro.ContaReceber.AjustarDescricaoParcela(descricao, parcelas, parcelas);
        return final.Length > TamanhoMaximoDescricao
            ? $"Com {parcelas} parcelas, a descrição deve ter no máximo {maximo} caracteres (o número da parcela é acrescentado ao fim)."
            : null;
    }

    public static void GarantirDataLiquidacao(DateOnly dataLiquidacao, DateOnly hoje, bool receber)
    {
        if (dataLiquidacao > hoje)
            throw new ApplicationValidationException(MensagemDataFutura(receber),
                new Dictionary<string, string[]> { ["DataLiquidacao"] = [MensagemDataFutura(receber)] });
    }
}
