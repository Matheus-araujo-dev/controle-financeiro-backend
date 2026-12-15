namespace ControleFinanceiro.Contracts.Financeiro.Common;

/// <summary>
/// Código de pagamento de uma conta a pagar. <c>Tipo</c>: PIX_COPIA_E_COLA, CHAVE_PIX,
/// BOLETO_BANCARIO ou BOLETO_ARRECADACAO. O código efetivo é o da conta ou, sem ele, a chave Pix
/// padrão do recebedor (<c>OrigemEfetivo</c>: CONTA ou PESSOA).
/// </summary>
public sealed record CodigoPagamentoResponse(
    string? Codigo,
    string? Tipo,
    string? TipoDescricao,
    string? CodigoEfetivo,
    string? TipoEfetivo,
    string? TipoEfetivoDescricao,
    string? OrigemEfetivo);

public sealed record AnalisarCodigoPagamentoRequest(string Codigo);

/// <summary>Resultado da análise de um código: tipo detectado, código normalizado e, quando o código traz, valor e vencimento.</summary>
public sealed record CodigoPagamentoAnaliseResponse(
    bool Valido,
    string? Codigo,
    string? Tipo,
    string? TipoDescricao,
    decimal? Valor,
    DateOnly? Vencimento,
    string? NomeRecebedor,
    string? Erro);

/// <summary>Código encontrado em um arquivo. <c>Fonte</c>: TEXTO_PDF (texto do PDF) ou INFORMADO (lido no navegador, ex.: QR Code).</summary>
public sealed record CodigoPagamentoCandidatoResponse(
    string Codigo,
    string Tipo,
    string TipoDescricao,
    decimal? Valor,
    DateOnly? Vencimento,
    string? NomeRecebedor,
    string Fonte,
    int? Pagina);

public sealed record ExtrairCodigosPagamentoResponse(
    IReadOnlyCollection<CodigoPagamentoCandidatoResponse> Candidatos,
    IReadOnlyCollection<string> Avisos);

/// <summary>Código de uma competência ("yyyy-MM") da recorrência; código vazio remove.</summary>
public sealed record CodigoPagamentoCompetenciaRequest(string Competencia, string? Codigo);

public sealed record DefinirCodigosPagamentoRecorrenciaRequest(IReadOnlyCollection<CodigoPagamentoCompetenciaRequest> Itens);

/// <summary>
/// Linha da tabela de códigos por competência: o código da regra para o mês e, se a ocorrência
/// do mês já foi gerada, seus dados e o código que ela tem hoje.
/// </summary>
public sealed record CodigoPagamentoCompetenciaResponse(
    string Competencia,
    string? Codigo,
    string? Tipo,
    Guid? ContaId,
    DateOnly? DataVencimento,
    decimal? Valor,
    string? StatusCodigo,
    string? CodigoConta);

public sealed record CodigosPagamentoRecorrenciaResponse(
    Guid RecorrenciaId,
    IReadOnlyCollection<CodigoPagamentoCompetenciaResponse> Itens,
    int OcorrenciasAtualizadas = 0);
