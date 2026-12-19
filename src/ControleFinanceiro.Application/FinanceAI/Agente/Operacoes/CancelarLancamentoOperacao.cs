using ControleFinanceiro.Application.FinanceAI.Tools;
using ControleFinanceiro.Application.Financeiro.ContasPagar;
using ControleFinanceiro.Application.Financeiro.ContasReceber;
using ControleFinanceiro.Contracts.Financeiro.ContasPagar;
using ControleFinanceiro.Contracts.Financeiro.ContasReceber;

namespace ControleFinanceiro.Application.FinanceAI.Agente.Operacoes;

/// <summary>
/// Cancela uma conta a pagar ou a receber pelo mesmo AppService da tela:
/// bloqueio de fatura fechada/paga, conta parcialmente paga, movimentação
/// econômica, compra planejada de origem, recorrência, parcelas e, quando
/// pedido, o cancelamento junto da conta vinculada (CancelarContaVinculada).
/// </summary>
public sealed class CancelarLancamentoOperacao(
    IContaPagarQueryService consultaPagar,
    IContaReceberQueryService consultaReceber,
    ContaPagarAppService cancelamentoPagar,
    ContaReceberAppService cancelamentoReceber) : IOperacaoAgente
{
    public const string AvisoRecorrenciaMantida =
        "A recorrência não é alterada: se estiver ativa, as próximas contas seguem sendo geradas; se estiver pausada, continua pausada.";

    public string Nome => "cancelar_lancamento";

    public string Titulo => "Cancelar lançamento";

    public string Descricao =>
        "Cancela uma conta a pagar ou a receber pelas mesmas regras da tela: com pagamento parcial, só o restante é cancelado " +
        "(a conta fica liquidada pelo valor já pago); compra em fatura fechada ou paga não pode ser cancelada; parcelas seguintes " +
        "do parcelamento: o usuário escolhe se cancela só esta ou também as seguintes (obrigatório, como na tela); conta de recorrência: o usuário escolhe se pausa a recorrência " +
        "(pausarRecorrencia, obrigatório, sem padrão); conta gerada de compra planejada: o usuário escolhe se cancela o planejamento ou o devolve a 'planejada' " +
        "(cancelarPlanejamento, obrigatório, sem padrão). Sem a escolha, a ferramenta devolve a pergunta e não grava. Contas liquidadas precisam " +
        "ser estornadas antes (estornar_lancamento). Membro e administrador podem cancelar, como na tela. Para achar o ID use buscar_contas_a_pagar/buscar_contas_a_receber.";

    public IReadOnlyList<CampoOperacao> Campos { get; } =
    [
        new("id", TipoCampo.Texto, "ID do lançamento a cancelar.", Obrigatorio: true),
        new("tipo", TipoCampo.Texto, "'pagar' ou 'receber' (opcional: sem ele, o ID é procurado nos dois).",
            Valores: [LancamentoExistente.TipoPagar, LancamentoExistente.TipoReceber]),
        new("cancelarParcelasFuturas", TipoCampo.Booleano,
            "Lançamento parcelado com parcelas seguintes (inclusive a 1ª parcela): escolha obrigatória, como na tela. true cancela também as parcelas seguintes em aberto; false cancela só esta."),
        new("pausarRecorrencia", TipoCampo.Booleano,
            "Lançamento de uma recorrência: escolha obrigatória, como na tela (sem padrão). true pausa a recorrência e cancela as ocorrências futuras não pagas; false cancela só este lançamento e não altera a recorrência (se estiver ativa, continua gerando contas; se estiver pausada, segue pausada)."),
        new("cancelarPlanejamento", TipoCampo.Booleano,
            "Conta gerada de compra planejada: escolha obrigatória, como na tela (sem padrão). true cancela também o planejamento; false devolve a compra planejada a 'planejada'."),
        new("cancelarContaVinculada", TipoCampo.Booleano,
            "Lançamento com conta vinculada (reembolso): cancelar também a conta vinculada, como na tela. Padrão: não.")
    ];

    public async Task<PlanoOperacao> PlanejarAsync(DadosOperacao dados, ToolContext contexto, CancellationToken cancellationToken)
    {
        var plano = new PlanoOperacao();
        var lancamento = await LancamentoExistente.CarregarAsync(plano, dados, consultaPagar, consultaReceber, cancellationToken);
        if (lancamento is null)
            return plano;

        plano.Definir("id", lancamento.Rotulo, lancamento.Exibicao, lancamento.Id, OrigemValor.Informado);

        if (lancamento.Cancelado)
        {
            plano.Pendente("id", "Esse lançamento já está cancelado.");
            return plano;
        }

        if (lancamento.Liquidado)
        {
            plano.Pendente("id", "Lançamento liquidado não pode ser cancelado: estorne o pagamento/recebimento antes (estornar_lancamento).");
            return plano;
        }

        bool? cancelarVinculada = null;
        if (dados.Booleano("cancelarContaVinculada") == true && lancamento.ContaVinculada is null)
        {
            plano.Pendente("cancelarContaVinculada", "Esse lançamento não tem conta vinculada; não há vinculada para cancelar junto.");
            return plano;
        }

        if (lancamento.ContaVinculada is { } vinculada)
        {
            cancelarVinculada = dados.Booleano("cancelarContaVinculada");
            var origemVinculada = cancelarVinculada is null ? OrigemValor.Padrao : OrigemValor.Informado;
            cancelarVinculada ??= false;
            plano.Definir("cancelarContaVinculada", "Cancelar também a conta vinculada",
                $"{Formato.SimNao(cancelarVinculada.Value)} ({vinculada.Descricao})",
                cancelarVinculada.Value, origemVinculada);
        }

        if (lancamento.Parcial)
        {
            plano.Avisar($"Há {Formato.Moeda(lancamento.ValorPago ?? 0m)} já pago: só o restante é cancelado e a conta fica liquidada pelo valor pago.");
            plano.Comando = new Cancelamento(lancamento, null, null, null, cancelarVinculada);
            plano.AdicionarPendencias(dados.ErrosFormato);
            return plano;
        }

        // Como na tela (SummarySidebar), na mesma ordem: compra planejada, recorrência e parcelas.
        // Cada pergunta só aparece quando a condição se aplica e não tem padrão: sem escolha, não grava.
        bool? cancelarPlanejamento = null;
        if (lancamento.Pagar?.OrigemCompraPlanejadaId is not null)
        {
            cancelarPlanejamento = dados.Booleano("cancelarPlanejamento");
            if (cancelarPlanejamento is null)
            {
                plano.Pendente("cancelarPlanejamento",
                    "Esta conta nasceu de uma compra planejada. Cancelar também o planejamento ou devolver a compra ao status 'planejada'?",
                    [
                        new OpcaoSugerida("false", "Não, manter planejamento (volta a 'planejada')"),
                        new OpcaoSugerida("true", "Sim, cancelar planejamento")
                    ]);
                return plano;
            }

            plano.Definir("cancelarPlanejamento", "Cancelar a compra planejada de origem",
                Formato.SimNao(cancelarPlanejamento.Value), cancelarPlanejamento.Value, OrigemValor.Informado);
            if (!cancelarPlanejamento.Value)
                plano.Avisar("A compra planejada de origem volta para 'planejada'.");
        }

        bool? pausarRecorrencia = null;
        if (lancamento.EhRecorrente)
        {
            pausarRecorrencia = dados.Booleano("pausarRecorrencia");
            if (pausarRecorrencia is null)
            {
                plano.Pendente("pausarRecorrencia",
                    "Este lançamento é recorrente (pertence a uma recorrência). Deseja pausar a recorrência para que novas contas não sejam geradas?",
                    [
                        new OpcaoSugerida("false", "Cancelar apenas este lançamento"),
                        new OpcaoSugerida("true", "Cancelar e pausar a recorrência (cancela as ocorrências futuras não pagas)")
                    ]);
                return plano;
            }

            plano.Definir("pausarRecorrencia", "Pausar a recorrência", Formato.SimNao(pausarRecorrencia.Value), pausarRecorrencia.Value, OrigemValor.Informado);
            plano.Avisar(pausarRecorrencia.Value
                ? "A recorrência será pausada e as ocorrências futuras não pagas serão canceladas."
                : AvisoRecorrenciaMantida);
        }

        bool? parcelasFuturas = null;
        // Como na tela: havendo parcelas seguintes, o usuário escolhe explicitamente (sem padrão)
        // entre cancelar só esta parcela ou também as seguintes em aberto.
        if (lancamento.GrupoParcelamentoId is not null && lancamento.QuantidadeParcelas > 1
            && lancamento.NumeroParcela < lancamento.QuantidadeParcelas)
        {
            parcelasFuturas = dados.Booleano("cancelarParcelasFuturas");
            if (parcelasFuturas is null)
            {
                plano.Pendente("cancelarParcelasFuturas",
                    $"Este lançamento é a parcela {lancamento.NumeroParcela} de {lancamento.QuantidadeParcelas}. Cancelar só esta parcela ou também as parcelas seguintes ainda em aberto?",
                    [
                        new OpcaoSugerida("false", "Cancelar só esta parcela"),
                        new OpcaoSugerida("true", "Cancelar esta e as parcelas seguintes em aberto")
                    ]);
                return plano;
            }

            plano.Definir("cancelarParcelasFuturas", "Cancelar parcelas seguintes em aberto",
                $"{Formato.SimNao(parcelasFuturas.Value)} (parcela {lancamento.NumeroParcela}/{lancamento.QuantidadeParcelas})",
                parcelasFuturas.Value, OrigemValor.Informado);
        }

        plano.Comando = new Cancelamento(lancamento, parcelasFuturas, pausarRecorrencia, cancelarPlanejamento, cancelarVinculada);
        plano.AdicionarPendencias(dados.ErrosFormato);
        return plano;
    }

    public async Task<object> ExecutarAsync(PlanoOperacao plano, ToolContext contexto, CancellationToken cancellationToken)
    {
        var cancelamento = (Cancelamento)plano.Comando!;
        var lancamento = cancelamento.Lancamento;

        if (lancamento.Tipo == LancamentoExistente.TipoPagar)
        {
            var conta = await cancelamentoPagar.CancelarAsync(lancamento.Id,
                new CancelarContaPagarRequest(cancelamento.CancelarPlanejamento, cancelamento.PausarRecorrencia, cancelamento.CancelarParcelasFuturas, cancelamento.CancelarContaVinculada),
                cancellationToken) ?? throw new InvalidOperationException("Conta a pagar não encontrada.");
            return new { id = conta.Id, tipo = lancamento.Tipo, descricao = conta.Descricao, status = conta.StatusNome, valor = conta.ValorLiquido };
        }

        var receber = await cancelamentoReceber.CancelarAsync(lancamento.Id,
            new CancelarContaReceberRequest(cancelamento.PausarRecorrencia, cancelamento.CancelarParcelasFuturas, cancelamento.CancelarContaVinculada),
            cancellationToken) ?? throw new InvalidOperationException("Conta a receber não encontrada.");
        return new { id = receber.Id, tipo = lancamento.Tipo, descricao = receber.Descricao, status = receber.StatusNome, valor = receber.ValorLiquido };
    }

    private sealed record Cancelamento(
        LancamentoExistente Lancamento,
        bool? CancelarParcelasFuturas,
        bool? PausarRecorrencia,
        bool? CancelarPlanejamento,
        bool? CancelarContaVinculada);
}
