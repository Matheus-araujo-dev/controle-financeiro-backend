using ControleFinanceiro.Application.FinanceAI.Tools;
using ControleFinanceiro.Application.Financeiro.ContasPagar;
using ControleFinanceiro.Application.Financeiro.ContasReceber;

namespace ControleFinanceiro.Application.FinanceAI.Agente.Operacoes;

/// <summary>
/// Estorna a baixa (pagamento/recebimento) de uma conta a pagar ou a receber pelo
/// mesmo serviço da tela (<c>EstornarAsync</c>): só conta liquidada ou com pagamento
/// parcial pode ser estornada, compra em fatura fechada/paga é bloqueada, as
/// movimentações realizadas da baixa são canceladas e a conta volta a ficar em
/// aberto (compra de cartão volta para "em fatura"). É o caminho para depois
/// alterar ou cancelar um lançamento já baixado.
/// </summary>
public sealed class EstornarLancamentoOperacao(
    IContaPagarQueryService consultaPagar,
    IContaReceberQueryService consultaReceber,
    IContaPagarCommandService comandosPagar,
    IContaReceberCommandService comandosReceber) : IOperacaoAgente
{
    public string Nome => "estornar_lancamento";

    public string Titulo => "Estornar baixa de lançamento";

    public string Descricao =>
        "Estorna o pagamento/recebimento de uma conta a pagar ou a receber já baixada, pelas mesmas regras da tela: " +
        "só conta liquidada ou com pagamento parcial pode ser estornada; compra em fatura fechada ou paga é bloqueada; " +
        "as movimentações da baixa são canceladas e a conta volta a ficar em aberto. " +
        "Use antes de alterar ou cancelar um lançamento liquidado. Para achar o ID use buscar_contas_a_pagar/buscar_contas_a_receber.";

    public IReadOnlyList<CampoOperacao> Campos { get; } =
    [
        new("id", TipoCampo.Texto, "ID do lançamento cuja baixa será estornada.", Obrigatorio: true),
        new("tipo", TipoCampo.Texto, "'pagar' ou 'receber' (opcional: sem ele, o ID é procurado nos dois).",
            Valores: [LancamentoExistente.TipoPagar, LancamentoExistente.TipoReceber])
    ];

    public async Task<PlanoOperacao> PlanejarAsync(DadosOperacao dados, ToolContext contexto, CancellationToken cancellationToken)
    {
        var plano = new PlanoOperacao();
        var lancamento = await LancamentoExistente.CarregarAsync(plano, dados, consultaPagar, consultaReceber, cancellationToken);
        if (lancamento is null)
            return plano;

        plano.Definir("id", lancamento.Rotulo, lancamento.Exibicao, lancamento.Id, OrigemValor.Informado);

        if (!lancamento.Liquidado && !lancamento.Parcial)
        {
            plano.Pendente("id",
                $"Esse lançamento está '{lancamento.StatusNome}': só conta liquidada ou com pagamento parcial pode ter a baixa estornada.");
            return plano;
        }

        var valorBaixado = lancamento.ValorPago ?? lancamento.ValorLiquido;
        plano.Definir("valorBaixado", "Valor da baixa a estornar", Formato.Moeda(valorBaixado), valorBaixado, OrigemValor.Padrao);
        plano.Avisar(lancamento.CartaoId is not null
            ? "A compra volta para 'em fatura' e a movimentação da baixa é cancelada; se a fatura estava paga, ela é reaberta (regra da tela)."
            : "A conta volta a ficar em aberto pelo valor total e as movimentações da baixa são canceladas.");

        plano.Comando = lancamento;
        plano.AdicionarPendencias(dados.ErrosFormato);
        return plano;
    }

    public async Task<object> ExecutarAsync(PlanoOperacao plano, ToolContext contexto, CancellationToken cancellationToken)
    {
        var lancamento = (LancamentoExistente)plano.Comando!;

        if (lancamento.Tipo == LancamentoExistente.TipoPagar)
        {
            var conta = await comandosPagar.EstornarAsync(lancamento.Id, cancellationToken)
                ?? throw new InvalidOperationException("Conta a pagar não encontrada.");
            return Resultado(conta.Id, lancamento.Tipo, conta.Descricao, conta.StatusNome, conta.ValorLiquido, conta.ValorPago);
        }

        var receber = await comandosReceber.EstornarAsync(lancamento.Id, cancellationToken)
            ?? throw new InvalidOperationException("Conta a receber não encontrada.");
        return Resultado(receber.Id, lancamento.Tipo, receber.Descricao, receber.StatusNome, receber.ValorLiquido, receber.ValorPago);
    }

    private static object Resultado(Guid id, string tipo, string descricao, string status, decimal valor, decimal? valorPago) => new
    {
        id,
        tipo,
        descricao,
        status,
        valor,
        totalBaixado = valorPago
    };
}
