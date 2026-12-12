using ControleFinanceiro.SharedKernel.Common;

namespace ControleFinanceiro.Domain.Common;

/// <summary>
/// Registro de uma operação de criação feita com a chave de idempotência enviada pelo cliente
/// (cabeçalho <c>Idempotency-Key</c>). Repetir a mesma chave na mesma operação devolve o recurso já
/// criado em vez de criar outro (duplo clique, reenvio por timeout).
/// </summary>
public sealed class ChaveIdempotencia : TenantEntity
{
    public const int TamanhoMaximoChave = 100;
    public const int TamanhoMaximoOperacao = 60;

    private ChaveIdempotencia()
    {
    }

    public string Operacao { get; private set; } = string.Empty;

    public string Chave { get; private set; } = string.Empty;

    public Guid RecursoId { get; private set; }

    public static ChaveIdempotencia Criar(string operacao, string chave, Guid recursoId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operacao);
        ArgumentException.ThrowIfNullOrWhiteSpace(chave);
        if (operacao.Length > TamanhoMaximoOperacao)
            throw new ArgumentException("Operação longa demais.", nameof(operacao));
        if (chave.Trim().Length > TamanhoMaximoChave)
            throw new ArgumentException("Chave de idempotência longa demais.", nameof(chave));
        if (recursoId == Guid.Empty)
            throw new ArgumentException("Recurso é obrigatório.", nameof(recursoId));

        return new ChaveIdempotencia { Operacao = operacao, Chave = chave.Trim(), RecursoId = recursoId };
    }
}
