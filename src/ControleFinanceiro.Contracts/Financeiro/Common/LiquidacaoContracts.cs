namespace ControleFinanceiro.Contracts.Financeiro.Common;

/// <summary>
/// Uma parte de uma liquidação dividida em mais de um meio de pagamento: quanto saiu (ou entrou)
/// por qual conta bancária. Cada item gera uma movimentação realizada própria.
/// </summary>
/// <param name="ContaBancariaId">Conta bancária movimentada por este meio.</param>
/// <param name="Valor">Valor pago por este meio (maior que zero, até 2 casas decimais).</param>
/// <param name="FormaPagamentoId">Forma de pagamento usada neste meio; opcional, apenas validada.</param>
public sealed record MeioPagamentoLiquidacaoRequest(
    Guid ContaBancariaId,
    decimal Valor,
    Guid? FormaPagamentoId = null);
