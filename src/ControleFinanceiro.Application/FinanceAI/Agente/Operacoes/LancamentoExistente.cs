using ControleFinanceiro.Application.Financeiro.ContasPagar;
using ControleFinanceiro.Application.Financeiro.ContasReceber;
using ControleFinanceiro.Contracts.Financeiro.Common;
using ControleFinanceiro.Contracts.Financeiro.ContasPagar;
using ControleFinanceiro.Contracts.Financeiro.ContasReceber;

namespace ControleFinanceiro.Application.FinanceAI.Agente.Operacoes;

/// <summary>
/// Conta a pagar ou a receber já gravada, carregada pelos serviços de consulta
/// da tela. As operações de alterar/cancelar partem dela e delegam a gravação
/// aos serviços de aplicação (as mesmas regras da tela).
/// </summary>
public sealed record LancamentoExistente(
    string Tipo,
    ContaPagarDetalheResponse? Pagar,
    ContaReceberDetalheResponse? Receber)
{
    public const string TipoPagar = "pagar";
    public const string TipoReceber = "receber";

    public Guid Id => Pagar?.Id ?? Receber!.Id;
    public string Descricao => Pagar?.Descricao ?? Receber!.Descricao;
    public string StatusCodigo => Pagar?.StatusCodigo ?? Receber!.StatusCodigo;
    public string StatusNome => Pagar?.StatusNome ?? Receber!.StatusNome;
    public DateOnly DataVencimento => Pagar?.DataVencimento ?? Receber!.DataVencimento;
    public decimal ValorOriginal => Pagar?.ValorOriginal ?? Receber!.ValorOriginal;
    public decimal ValorLiquido => Pagar?.ValorLiquido ?? Receber!.ValorLiquido;
    public decimal? ValorPago => Pagar is not null ? Pagar.ValorPago : Receber!.ValorPago;
    public int NumeroParcela => Pagar?.NumeroParcela ?? Receber!.NumeroParcela;
    public int QuantidadeParcelas => Pagar?.QuantidadeParcelas ?? Receber!.QuantidadeParcelas;
    public Guid? GrupoParcelamentoId => Pagar is not null ? Pagar.GrupoParcelamentoId : Receber!.GrupoParcelamentoId;
    public bool EhRecorrente => Pagar?.EhRecorrente ?? Receber!.EhRecorrente;
    public Guid? CartaoId => Pagar is not null ? Pagar.CartaoId : Receber!.CartaoId;
    public string? Observacao => Pagar is not null ? Pagar.Observacao : Receber!.Observacao;
    public string Contraparte => Pagar?.RecebedorNome ?? Receber!.PagadorNome;
    public ContaVinculadaResumo? ContaVinculada => Pagar is not null ? Pagar.ContaVinculada : Receber!.ContaVinculada;

    public bool Cancelado => StatusCodigo == "CANCELADA";
    public bool Liquidado => StatusCodigo == "LIQUIDADA";
    public bool Parcial => StatusCodigo == "PARCIAL";

    public string Rotulo => Tipo == TipoPagar ? "Conta a pagar" : "Conta a receber";

    public string Exibicao =>
        $"{Descricao} — {Contraparte} — {Formato.Moeda(ValorLiquido)} — venc. {Formato.Data(DataVencimento)} ({StatusNome})";

    /// <summary>
    /// Carrega pelo ID. Sem tipo, procura nas contas a pagar e depois nas a receber.
    /// Registra a pendência no plano quando não encontra.
    /// </summary>
    public static async Task<LancamentoExistente?> CarregarAsync(
        PlanoOperacao plano,
        DadosOperacao dados,
        IContaPagarQueryService pagar,
        IContaReceberQueryService receber,
        CancellationToken cancellationToken)
    {
        var tipo = LiquidarLancamentoOperacao.NormalizarTipo(dados.Texto("tipo"));
        if (dados.Informado("tipo") && tipo is null)
        {
            plano.Pendente("tipo", "Tipo deve ser 'pagar' ou 'receber'.",
                [new OpcaoSugerida(TipoPagar, "Conta a pagar"), new OpcaoSugerida(TipoReceber, "Conta a receber")]);
            return null;
        }

        var termo = dados.Texto("id");
        if (termo is null || !Guid.TryParse(termo, out var id))
        {
            plano.Pendente("id", termo is null
                ? "Informe o ID do lançamento (use buscar_contas_a_pagar ou buscar_contas_a_receber para localizá-lo)."
                : $"'{termo}' não é um ID válido. Use buscar_contas_a_pagar ou buscar_contas_a_receber para localizar o lançamento.");
            return null;
        }

        if ((tipo is null or TipoPagar) && await pagar.ObterPorIdAsync(id, cancellationToken) is { } contaPagar)
            return new LancamentoExistente(TipoPagar, contaPagar, null);

        if ((tipo is null or TipoReceber) && await receber.ObterPorIdAsync(id, cancellationToken) is { } contaReceber)
            return new LancamentoExistente(TipoReceber, null, contaReceber);

        plano.Pendente("id", $"Não encontrei lançamento com ID {id}. Use buscar_contas_a_pagar ou buscar_contas_a_receber para localizá-lo.");
        return null;
    }
}
