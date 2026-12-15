using System.Text.Json;

namespace ControleFinanceiro.Contracts.Lote;

/// <summary>
/// Um item do lote: a ação (ex.: criar, editar, excluir, liquidar), o id do registro (quando a ação
/// age sobre um existente) e os dados — o mesmo corpo da operação individual.
/// </summary>
public sealed record ItemLoteRequest(string Acao, Guid? Id = null, JsonElement? Dados = null);

/// <summary>Lote de até 500 itens. Atomico = tudo ou nada; padrão: cada item é independente.</summary>
public sealed record LoteRequest(IReadOnlyList<ItemLoteRequest> Itens, bool? Atomico = null);

/// <summary>Resultado de um item: status "ok", "recusado" ou "erro".</summary>
public sealed record ItemLoteResponse(int Indice, string Status, Guid? Id, string? Motivo, string? Detalhe = null);

/// <summary>
/// Relatório do lote. Na prévia (?simular=true) nada foi gravado; na execução, OperacaoId permite
/// desfazer o lote inteiro (POST /api/v1/operacoes/{id}/desfazer).
/// </summary>
public sealed record LoteResponse(
    Guid? OperacaoId,
    bool Simulado,
    bool Atomico,
    int Total,
    int Ok,
    int Recusados,
    int Erros,
    IReadOnlyList<ItemLoteResponse> Itens);

public sealed record DesfazerOperacaoResponse(Guid OperacaoId, int Revertidos, string Mensagem);

/// <summary>Tipos aceitos na lixeira.</summary>
public static class TiposLixeira
{
    public const string ContaPagar = "conta_pagar";
    public const string ContaReceber = "conta_receber";
    public const string ItemFatura = "item_fatura";
    public const string Pessoa = "pessoa";
    public const string Categoria = "categoria";
    public const string Recorrencia = "recorrencia";

    public static readonly IReadOnlyList<string> Todos = [ContaPagar, ContaReceber, ItemFatura, Pessoa, Categoria, Recorrencia];
}

public sealed record ItemLixeiraResponse(
    string Tipo,
    Guid Id,
    string Descricao,
    decimal? Valor,
    DateTime ExcluidoEmUtc,
    DateTime ExpiraEmUtc,
    int DiasRestantes,
    /// <summary>Quantos registros dependentes voltam junto (ex.: ocorrências da recorrência).</summary>
    int Dependentes);

public sealed record LixeiraListResponse(IReadOnlyList<ItemLixeiraResponse> Itens, int Total, int Pagina, int TamanhoPagina);

public sealed record ItemRestaurarRequest(string Tipo, Guid Id);

public sealed record RestaurarLixeiraRequest(IReadOnlyList<ItemRestaurarRequest> Itens, bool? Atomico = null);
