using ControleFinanceiro.Contracts.Financeiro.Movimentacoes;

namespace ControleFinanceiro.Contracts.Dashboard;

public enum DashboardFluxoCaixaVisao
{
    Caixa = 1,
    Economica = 2
}

public enum DashboardCentralPrevisaoOrigem
{
    Recorrencia = 1,
    Parcela = 2,
    CompraRecorrenteImportada = 3,
    CompraPlanejada = 4,
    ContaFuturaGerada = 5
}

public enum DashboardCentralPrevisaoStatus
{
    Realizado = 1,
    Previsto = 2,
    Substituido = 3
}

public sealed record DashboardResumoQueryRequest
{
    public string? MesReferencia { get; init; }

    public DateOnly? DataReferencia { get; init; }

    public int DiasProjetados { get; init; } = 15;

    public IReadOnlyCollection<Guid>? ContaBancariaIds { get; init; }
}

public sealed record DashboardFluxoCaixaQueryRequest
{
    public string? MesReferencia { get; init; }

    public DateOnly? DataInicial { get; init; }

    public int Dias { get; init; } = 15;

    public DashboardFluxoCaixaVisao Visao { get; init; } = DashboardFluxoCaixaVisao.Caixa;

    public IReadOnlyCollection<Guid>? ContaBancariaIds { get; init; }
}

public sealed record DashboardContaGerencialResumoQueryRequest
{
    public string? MesReferencia { get; init; }

    public DateOnly? DataInicial { get; init; }

    public int Dias { get; init; } = 30;

    public string? Tipo { get; init; }

    public Guid? ResponsavelId { get; init; }
}

public sealed record DashboardContaGerencialSerieQueryRequest
{
    public string? MesReferencia { get; init; }

    public DateOnly? DataInicial { get; init; }

    public int Dias { get; init; } = 30;

    public string? Tipo { get; init; }

    public Guid? ContaGerencialId { get; init; }
}

public sealed record DashboardContaGerencialLancamentosQueryRequest
{
    public string? MesReferencia { get; init; }

    public DateOnly? DataInicial { get; init; }

    public int Dias { get; init; } = 30;

    public string? Tipo { get; init; }

    public Guid? ContaGerencialId { get; init; }
}

public sealed record DashboardCentralPrevisaoQueryRequest
{
    public string? MesReferencia { get; init; }

    public DateOnly? DataInicial { get; init; }

    public int Dias { get; init; } = 30;

    /// <summary>Uma ou mais origens (repita o parâmetro: origem=Recorrencia&amp;origem=Parcela). Vazio = todas.</summary>
    public IReadOnlyCollection<DashboardCentralPrevisaoOrigem>? Origem { get; init; }

    /// <summary>Um ou mais status (repita o parâmetro). Vazio = todos.</summary>
    public IReadOnlyCollection<DashboardCentralPrevisaoStatus>? Status { get; init; }
}

public sealed record DashboardCentralPrevisaoItensQueryRequest
{
    public string? MesReferencia { get; init; }

    public DateOnly? DataInicial { get; init; }

    public int Dias { get; init; } = 30;

    public DateOnly? Data { get; init; }

    /// <summary>Uma ou mais origens (repita o parâmetro: origem=Recorrencia&amp;origem=Parcela). Vazio = todas.</summary>
    public IReadOnlyCollection<DashboardCentralPrevisaoOrigem>? Origem { get; init; }

    /// <summary>Um ou mais status (repita o parâmetro). Vazio = todos.</summary>
    public IReadOnlyCollection<DashboardCentralPrevisaoStatus>? Status { get; init; }
}

public sealed record DashboardResumoResponse(
    decimal SaldoAtual,
    decimal TotalAPagar,
    decimal TotalAReceber,
    decimal SaldoProjetado,
    bool RiscoSaldoNegativo,
    IReadOnlyCollection<DashboardContaResumoResponse> ContasVencidas,
    IReadOnlyCollection<DashboardContaResumoResponse> ContasAVencer,
    IReadOnlyCollection<DashboardMovimentacaoResumoResponse> MovimentacoesRecentes)
{
    /// <summary>
    /// Quantas obrigações compõem <see cref="TotalAPagar"/>: contas a pagar em aberto (compras no
    /// cartão não contam sozinhas) e faturas não pagas que ainda não têm conta consolidada.
    /// </summary>
    public int QuantidadeAPagar { get; init; }

    /// <summary>Quantas contas a receber em aberto compõem <see cref="TotalAReceber"/>.</summary>
    public int QuantidadeAReceber { get; init; }

    /// <summary>Parte de <see cref="TotalAPagar"/> já vencida (vencimento antes de hoje).</summary>
    public decimal TotalAPagarVencido { get; init; }

    /// <summary>Parte de <see cref="TotalAReceber"/> já vencida (vencimento antes de hoje).</summary>
    public decimal TotalAReceberVencido { get; init; }

    /// <summary>Quantos itens a pagar estão vencidos (compõem <see cref="TotalAPagarVencido"/>).</summary>
    public int QuantidadeAPagarVencidas { get; init; }

    /// <summary>Quantos itens a receber estão vencidos (compõem <see cref="TotalAReceberVencido"/>).</summary>
    public int QuantidadeAReceberVencidas { get; init; }

    /// <summary>Total de itens vencidos (a lista <see cref="ContasVencidas"/> traz só os 5 primeiros).</summary>
    public int QuantidadeVencidas { get; init; }

    /// <summary>Total de itens a vencer (a lista <see cref="ContasAVencer"/> traz só os 10 primeiros).</summary>
    public int QuantidadeAVencer { get; init; }
}

/// <summary>
/// Item de pendência do dashboard. <c>TipoLancamento</c> é "ContaPagar", "ContaReceber" ou
/// "FaturaCartao" (fatura sem conta consolidada; <c>Id</c> é o da fatura). <c>Valor</c> é o saldo em aberto.
/// </summary>
public sealed record DashboardContaResumoResponse(
    Guid Id,
    string TipoLancamento,
    string Descricao,
    string PessoaNome,
    DateOnly DataVencimento,
    decimal Valor,
    string StatusCodigo,
    string StatusNome);

public sealed record DashboardMovimentacaoResumoResponse(
    Guid Id,
    DateOnly DataMovimentacao,
    TipoMovimentacaoResponse Tipo,
    NaturezaMovimentacaoResponse Natureza,
    decimal Valor,
    string? ObservacaoResumida,
    Guid? ContaPagarId,
    Guid? ContaReceberId,
    Guid? FaturaCartaoId);

public sealed record DashboardFluxoCaixaResponse(
    DashboardFluxoCaixaVisao Visao,
    DateOnly DataInicial,
    int Dias,
    bool RiscoSaldoNegativo,
    IReadOnlyCollection<DashboardFluxoCaixaDiaResponse> Itens);

public sealed record DashboardFluxoCaixaDiaResponse(
    DateOnly Data,
    decimal SaldoInicial,
    decimal EntradasPrevistas,
    decimal SaidasPrevistas,
    decimal SaldoFinalPrevisto,
    bool RiscoSaldoNegativo);

public sealed record DashboardContaGerencialResumoResponse(
    DateOnly DataInicial,
    int Dias,
    decimal TotalReceitas,
    decimal TotalDespesas,
    decimal Saldo,
    IReadOnlyCollection<DashboardContaGerencialResumoItemResponse> Itens);

public sealed record DashboardContaGerencialResumoItemResponse(
    Guid ContaGerencialId,
    string? Codigo,
    string Descricao,
    string Tipo,
    decimal ValorTotal,
    int QuantidadeLancamentos,
    DateOnly UltimaDataLancamento);

public sealed record DashboardContaGerencialSerieResponse(
    DateOnly DataInicial,
    int Dias,
    string? Tipo,
    Guid? ContaGerencialId,
    IReadOnlyCollection<DashboardContaGerencialSerieDiaResponse> Itens);

public sealed record DashboardContaGerencialSerieDiaResponse(
    DateOnly Data,
    decimal TotalReceitas,
    decimal TotalDespesas,
    decimal Saldo);

public sealed record DashboardContaGerencialLancamentosResponse(
    DateOnly DataInicial,
    int Dias,
    string Tipo,
    Guid ContaGerencialId,
    string? ContaGerencialCodigo,
    string ContaGerencialDescricao,
    IReadOnlyCollection<DashboardContaGerencialLancamentoItemResponse> Itens);

public sealed record DashboardContaGerencialLancamentoItemResponse(
    Guid LancamentoId,
    string TipoLancamento,
    string Descricao,
    string PessoaNome,
    DateOnly DataEmissao,
    DateOnly DataVencimento,
    decimal ValorLancamento,
    decimal ValorRateio,
    string StatusCodigo,
    string StatusNome);

public sealed record DashboardCentralPrevisaoResumoResponse(
    DateOnly DataInicial,
    int Dias,
    IReadOnlyCollection<DashboardCentralPrevisaoOrigem> Origem,
    IReadOnlyCollection<DashboardCentralPrevisaoStatus> Status,
    IReadOnlyCollection<DashboardCentralPrevisaoResumoItemResponse> Itens);

public sealed record DashboardCentralPrevisaoResumoItemResponse(
    DateOnly Data,
    TipoMovimentacaoResponse TipoMovimentacao,
    DashboardCentralPrevisaoOrigem Origem,
    DashboardCentralPrevisaoStatus Status,
    int QuantidadeItens,
    decimal ValorTotal);

public sealed record DashboardCentralPrevisaoItensResponse(
    DateOnly DataInicial,
    int Dias,
    DateOnly? Data,
    IReadOnlyCollection<DashboardCentralPrevisaoOrigem> Origem,
    IReadOnlyCollection<DashboardCentralPrevisaoStatus> Status,
    IReadOnlyCollection<DashboardCentralPrevisaoItemResponse> Itens);

public sealed record DashboardCentralPrevisaoItemResponse(
    string TipoReferencia,
    Guid ReferenciaId,
    DateOnly Data,
    TipoMovimentacaoResponse TipoMovimentacao,
    DashboardCentralPrevisaoOrigem Origem,
    DashboardCentralPrevisaoStatus Status,
    string Descricao,
    decimal Valor,
    string? PessoaNome,
    string? ResponsavelNome,
    Guid? ContaGerencialId,
    string? ContaGerencialCodigo,
    string? ContaGerencialDescricao);

public sealed record DashboardResponsavelQueryRequest
{
    public string? MesReferencia { get; init; }
    public DateOnly? DataInicial { get; init; }
    public int Dias { get; init; } = 30;
}

public sealed record DashboardResponsavelItemResponse(
    Guid? ResponsavelId,
    string ResponsavelNome,
    decimal TotalDespesas,
    decimal TotalDespesasCartao,
    decimal TotalReceitas,
    decimal SaldoLiquido,
    int QuantidadeLancamentos);

public sealed record DashboardResponsavelResumoResponse(
    DateOnly DataInicial,
    int Dias,
    decimal TotalDespesas,
    decimal TotalReceitas,
    IReadOnlyList<DashboardResponsavelItemResponse> Itens);

public sealed record DashboardComparativoMensalQueryRequest
{
    /// <summary>Quantidade de meses (2 a 12). Fora disso é recusado (400), nunca cortado em silêncio.</summary>
    public int Meses { get; init; } = 6;

    /// <summary>Último mês do comparativo (yyyy-MM). Padrão: mês atual.</summary>
    public string? MesReferencia { get; init; }
}

public sealed record DashboardComparativoMensalItemResponse(
    string Competencia,
    string CompetenciaLabel,
    decimal Receitas,
    decimal Despesas,
    decimal Saldo,
    decimal? VariacaoReceitas,
    decimal? VariacaoDespesas);

public sealed record DashboardComparativoMensalResponse(
    IReadOnlyList<DashboardComparativoMensalItemResponse> Itens);

public sealed record DashboardResultadoMesComposicaoQueryRequest
{
    /// <summary>Mês no formato yyyy-MM.</summary>
    public string Competencia { get; init; } = string.Empty;

    /// <summary>"receitas" ou "despesas".</summary>
    public string Tipo { get; init; } = "despesas";
}

public sealed record DashboardResultadoMesItemResponse(
    Guid Id,
    string Origem,
    string Descricao,
    DateOnly DataVencimento,
    decimal Valor,
    string Status,
    bool ItemCartao);

public sealed record DashboardResultadoMesComposicaoResponse(
    string Competencia,
    string Tipo,
    decimal Total,
    int Quantidade,
    IReadOnlyList<DashboardResultadoMesItemResponse> Itens);

public sealed record DashboardResultadoMesQueryRequest
{
    /// <summary>Mês no formato yyyy-MM.</summary>
    public string Competencia { get; init; } = string.Empty;
}

public sealed record DashboardResultadoMesResponse(
    string Competencia,
    decimal Receitas,
    decimal Despesas,
    decimal Saldo);
