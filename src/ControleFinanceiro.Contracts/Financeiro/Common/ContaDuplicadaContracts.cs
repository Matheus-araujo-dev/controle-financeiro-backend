namespace ControleFinanceiro.Contracts.Financeiro.Common;

/// <summary>Conta em aberto parecida com a que está sendo criada (aviso de possível duplicata).</summary>
public sealed record ContaDuplicadaResponse(
    Guid Id,
    string Descricao,
    string PessoaNome,
    decimal ValorLiquido,
    DateOnly DataVencimento,
    string StatusNome,
    string StatusCodigo);

/// <summary>
/// Resposta 409 (código <c>CONTA_DUPLICADA</c>) da criação de conta a pagar/receber: já existe conta em
/// aberto com a mesma descrição, vencimento, valor e pessoa. Repita o envio com <c>criarMesmoAssim=true</c>
/// para criar mesmo assim.
/// </summary>
public sealed record ContaDuplicadaErrorResponse(
    string Code,
    string Message,
    IReadOnlyList<ContaDuplicadaResponse> Duplicadas,
    string TraceId);
