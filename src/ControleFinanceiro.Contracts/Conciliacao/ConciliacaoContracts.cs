using ControleFinanceiro.Contracts.Common;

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
    decimal? ScoreSugestao);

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