using ControleFinanceiro.SharedKernel.Common;

namespace ControleFinanceiro.Domain.Financeiro;

public sealed class FaturaCartao : TenantEntity
{
    private FaturaCartao()
    {
    }

    public Guid CartaoId { get; private set; }

    public string Competencia { get; private set; } = string.Empty;

    public DateOnly DataFechamento { get; private set; }

    public DateOnly DataVencimento { get; private set; }

    /// <summary>
    /// Valor da fatura: o total impresso no documento importado (<see cref="ValorDocumento"/>) quando há
    /// um, senão a soma dos itens (<see cref="ValorConferido"/>). É o valor cobrado no pagamento e o da
    /// conta a pagar consolidada da fatura.
    /// </summary>
    public decimal ValorTotal { get; private set; }

    /// <summary>Soma dos itens lançados na fatura (compras e estornos), sempre recalculada.</summary>
    public decimal ValorConferido { get; private set; }

    /// <summary>
    /// Total lido do documento da última importação processada (PDF, ou CSV/OFX que tragam o total).
    /// Nulo enquanto nenhuma importação informou o total: a fatura vale a soma dos itens.
    /// </summary>
    public decimal? ValorDocumento { get; private set; }

    /// <summary>Diferença entre o total do documento e o que já foi lançado; zero sem documento.</summary>
    public decimal DiferencaConferencia => ValorDocumento.HasValue ? ValorDocumento.Value - ValorConferido : 0m;

    public DateOnly? DataPagamento { get; private set; }

    public Guid? ContaBancariaPagamentoId { get; private set; }

    public StatusFaturaCartao Status { get; private set; }

    public string? Observacao { get; private set; }

    /// <summary>
    /// Código para pagar a fatura (linha digitável/código de barras do boleto ou Pix copia e cola),
    /// já normalizado pela mesma regra das contas a pagar (<see cref="Financeiro.CodigoPagamento"/>).
    /// É só informação de como pagar: não altera valor nem status da fatura.
    /// </summary>
    public string? CodigoPagamento { get; private set; }

    public TipoCodigoPagamento? TipoCodigoPagamento { get; private set; }

    /// <summary>
    /// Define ou limpa (nulo) o código de pagamento. A fatura aberta ainda não tem documento do
    /// banco: o código só é aceito depois do fechamento (fechada ou paga).
    /// </summary>
    public void DefinirCodigoPagamento(CodigoPagamento? codigo)
    {
        if (codigo is not null && Status == StatusFaturaCartao.Aberta)
        {
            throw new InvalidOperationException("Feche a fatura antes de informar o código de pagamento.");
        }

        CodigoPagamento = codigo?.Valor;
        TipoCodigoPagamento = codigo?.Tipo;
    }

    public static FaturaCartao Criar(
        Guid cartaoId,
        string competencia,
        DateOnly dataFechamento,
        DateOnly dataVencimento,
        decimal valorTotal,
        string? observacao)
    {
        var fatura = new FaturaCartao();
        fatura.DefinirCampos(cartaoId, competencia, dataFechamento, dataVencimento, valorTotal, observacao);
        fatura.Status = StatusFaturaCartao.Aberta;
        return fatura;
    }

    /// <summary>
    /// Regra única do total da fatura (INT-15): soma do <c>ValorLiquido</c> dos itens — compras do
    /// cartão na competência, inclusive créditos de estorno com valor negativo —, arredondada em
    /// centavos. Quais contas são itens é decidido por <see cref="FaturaCartaoCompetencia"/> (cartão +
    /// mês do vencimento, contas não canceladas); a conta consolidada de pagamento nunca é item.
    /// O total lido do documento do banco vai para <see cref="ValorDocumento"/> e, quando existe, é o
    /// valor da fatura (<see cref="ValorTotal"/>); esta soma continua como <see cref="ValorConferido"/>.
    /// </summary>
    public static decimal CalcularTotal(IEnumerable<decimal> valoresDosItens)
    {
        ArgumentNullException.ThrowIfNull(valoresDosItens);
        return decimal.Round(valoresDosItens.Sum(), 2, MidpointRounding.AwayFromZero);
    }

    /// <summary>
    /// Aplica as datas e o total gerados a partir do cartão. Fatura fechada não é re-datada (só o
    /// total é recalculado) e fatura paga preserva datas e valor pago: nesses casos o retorno é
    /// <c>false</c>, para o chamador saber que as datas não foram aplicadas.
    /// </summary>
    public bool AtualizarDadosGerados(
        DateOnly dataFechamento,
        DateOnly dataVencimento,
        IEnumerable<decimal> valoresDosItens)
    {
        if (Status != StatusFaturaCartao.Aberta)
        {
            RecalcularTotal(valoresDosItens);
            return false;
        }

        DataFechamento = dataFechamento;
        DataVencimento = dataVencimento;
        RecalcularTotal(valoresDosItens);
        return true;
    }

    /// <summary>
    /// Recalcula o total a partir dos itens sem re-datar a fatura (faturas já fechadas: alterações
    /// nos dias do cartão não mexem em competências passadas). Fatura paga preserva o valor pago.
    /// O total pode ser zero ou negativo quando os créditos superam as compras (saldo credor).
    /// </summary>
    public void RecalcularTotal(IEnumerable<decimal> valoresDosItens)
    {
        var total = CalcularTotal(valoresDosItens);
        if (Status == StatusFaturaCartao.Paga)
        {
            return;
        }

        ValorConferido = total;
        ValorTotal = ValorDocumento ?? ValorConferido;
    }

    /// <summary>
    /// Grava o total lido do documento importado: a partir daí ele é o valor da fatura, ainda que os
    /// itens não tenham sido revisados. Uma nova importação substitui o valor anterior. Fatura paga não
    /// muda (o valor pago fica preservado) e o retorno é <c>false</c>; também é <c>false</c> quando o
    /// valor já era esse.
    /// </summary>
    public bool InformarValorDocumento(decimal valorDocumento)
    {
        if (Status == StatusFaturaCartao.Paga)
        {
            return false;
        }

        var valor = decimal.Round(valorDocumento, 2, MidpointRounding.AwayFromZero);
        if (ValorDocumento == valor && ValorTotal == valor)
        {
            return false;
        }

        ValorDocumento = valor;
        ValorTotal = valor;
        return true;
    }

    /// <summary>Fatura cujo dia de fechamento já passou: imutável quanto a datas.</summary>
    public bool EstaFechada(DateOnly hoje) => DataFechamento < hoje;

    public void Pagar(DateOnly dataPagamento, Guid contaBancariaPagamentoId, string? observacao)
    {
        if (Status == StatusFaturaCartao.Paga)
        {
            throw new InvalidOperationException("Fatura ja foi paga.");
        }

        if (contaBancariaPagamentoId == Guid.Empty)
        {
            throw new ArgumentException("Conta bancaria de pagamento e obrigatoria.", nameof(contaBancariaPagamentoId));
        }

        DataPagamento = dataPagamento;
        ContaBancariaPagamentoId = contaBancariaPagamentoId;
        Status = StatusFaturaCartao.Paga;
        Observacao = string.IsNullOrWhiteSpace(observacao) ? Observacao : observacao.Trim();
    }

    public void Fechar()
    {
        if (Status == StatusFaturaCartao.Paga)
        {
            throw new InvalidOperationException("Fatura ja foi paga e nao pode ser fechada.");
        }

        if (Status == StatusFaturaCartao.Fechada)
        {
            throw new InvalidOperationException("Fatura ja esta fechada.");
        }

        Status = StatusFaturaCartao.Fechada;
    }

    /// <summary>
    /// Desfaz o pagamento. A fatura volta para "Fechada" quando o dia de fechamento já passou
    /// (ARQ-12): voltar para "Aberta" a deixaria ser re-datada pela sincronização do cartão.
    /// </summary>
    public void ReabrirPagamento(DateOnly hoje)
    {
        if (Status != StatusFaturaCartao.Paga)
        {
            throw new InvalidOperationException("Apenas faturas pagas podem ser reabertas.");
        }

        DataPagamento = null;
        ContaBancariaPagamentoId = null;
        Status = EstaFechada(hoje) ? StatusFaturaCartao.Fechada : StatusFaturaCartao.Aberta;
    }

    public void Reabrir()
    {
        if (Status != StatusFaturaCartao.Fechada)
        {
            throw new InvalidOperationException("Apenas faturas fechadas podem ser reabertas por esta operação.");
        }

        Status = StatusFaturaCartao.Aberta;
        // O código era do documento do fechamento anterior: a fatura reaberta pode mudar de valor,
        // então o boleto/Pix antigo não pode voltar no próximo fechamento.
        CodigoPagamento = null;
        TipoCodigoPagamento = null;
    }

    private void DefinirCampos(
        Guid cartaoId,
        string competencia,
        DateOnly dataFechamento,
        DateOnly dataVencimento,
        decimal valorTotal,
        string? observacao)
    {
        if (cartaoId == Guid.Empty)
        {
            throw new ArgumentException("Cartao e obrigatorio.", nameof(cartaoId));
        }

        if (string.IsNullOrWhiteSpace(competencia))
        {
            throw new ArgumentException("Competencia e obrigatoria.", nameof(competencia));
        }

        CartaoId = cartaoId;
        Competencia = Financeiro.Competencia.Parse(competencia, nameof(competencia)).ToString();
        DataFechamento = dataFechamento;
        DataVencimento = dataVencimento;
        ValorTotal = decimal.Round(valorTotal, 2, MidpointRounding.AwayFromZero);
        ValorConferido = ValorTotal;
        Observacao = string.IsNullOrWhiteSpace(observacao) ? null : observacao.Trim();
    }
}
