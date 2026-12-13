using ControleFinanceiro.Contracts.Common;
using ControleFinanceiro.Contracts.Financeiro.Common;

namespace ControleFinanceiro.Contracts.Conciliacao;

public sealed record IniciarConciliacaoRequest(
    Guid ContaBancariaId);

public sealed record ConciliacaoResumoResponse(
    Guid Id,
    string NomeArquivo,
    string Formato,
    Guid ContaBancariaId,
    DateOnly DataInicio,
    DateOnly DataFim,
    int TotalItens,
    int ItensConciliados,
    string Status,
    DateTime CriadoEmUtc,
    /// <summary>Nome da conta bancária ("Conta removida" se ela não existir mais).</summary>
    string ContaBancariaNome = "");

/// <summary>Filtro da listagem paginada de conciliações (busca pelo nome do arquivo).</summary>
public sealed record ConciliacaoListQueryRequest : PageRequest
{
    public string? Busca { get; init; }
    public Guid? ContaBancariaId { get; init; }
}

public sealed record ItemConciliacaoResponse(
    Guid Id,
    DateOnly Data,
    string Descricao,
    decimal Valor,
    string? Documento,
    string Status,
    Guid? MovimentacaoVinculadaId,
    Guid? SugestaoMovimentacaoId,
    decimal? ScoreSugestao,
    /// <summary>UX-W-22: dados da movimentação sugerida, para a tela mostrar o par sem outra chamada.</summary>
    MovimentacaoConciliacaoResponse? SugestaoMovimentacao = null,
    /// <summary>UX-W-22: dados da movimentação vinculada ao item conciliado.</summary>
    MovimentacaoConciliacaoResponse? MovimentacaoVinculada = null);

/// <summary>Resumo da movimentação sugerida ou vinculada a um item do extrato (UX-W-22).</summary>
public sealed record MovimentacaoConciliacaoResponse(
    Guid Id,
    DateOnly Data,
    decimal Valor,
    /// <summary>"Entrada" ou "Saida".</summary>
    string Tipo,
    /// <summary>Observação da movimentação ou, sem ela, a descrição da conta de origem.</summary>
    string? Descricao,
    string StatusCodigo,
    string StatusNome);

public sealed record ConciliacaoDetalheResponse(
    Guid Id,
    string NomeArquivo,
    string Formato,
    Guid ContaBancariaId,
    DateOnly DataInicio,
    DateOnly DataFim,
    int TotalItens,
    int ItensConciliados,
    string Status,
    IReadOnlyCollection<ItemConciliacaoResponse> Itens,
    int LinhasIgnoradas = 0);

public sealed record ConciliarItemRequest(
    Guid? MovimentacaoId);

/// <summary>
/// UX-W-22: cria o lançamento de um item do extrato sem par. Débito vira conta a pagar e crédito
/// vira conta a receber, já liquidadas na conta bancária do extrato, na data e no valor do item.
/// </summary>
/// <param name="ContraparteId">Quem recebe (débito) ou quem paga (crédito).</param>
/// <param name="ResponsavelId">Pessoa da família responsável; vazio usa o padrão das contas.</param>
public sealed record CriarLancamentoItemExtratoRequest(
    string Descricao,
    Guid ContraparteId,
    Guid FormaPagamentoId,
    IReadOnlyList<RateioRequest> Rateios,
    Guid? ResponsavelId = null,
    string? Observacao = null);

public sealed record LancamentoItemExtratoResponse(
    Guid ItemId,
    Guid MovimentacaoId,
    Guid? ContaPagarId,
    Guid? ContaReceberId);