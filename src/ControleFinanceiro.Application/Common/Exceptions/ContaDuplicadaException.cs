using ControleFinanceiro.Contracts.Financeiro.Common;

namespace ControleFinanceiro.Application.Common.Exceptions;

/// <summary>
/// Aviso de possível duplicata na criação de conta a pagar/receber. Não é bloqueio: repetir com
/// <c>criarMesmoAssim=true</c> cria a conta. Mesmo aviso para tela, API e MCP.
/// </summary>
public sealed class ContaDuplicadaException(IReadOnlyList<ContaDuplicadaResponse> duplicadas)
    : Exception(Mensagem(duplicadas.Count))
{
    public IReadOnlyList<ContaDuplicadaResponse> Duplicadas { get; } = duplicadas;

    public static string Mensagem(int quantidade) => quantidade == 1
        ? "Já existe um lançamento em aberto com a mesma descrição, vencimento, valor e pessoa. Confirme para criar mesmo assim."
        : $"Existem {quantidade} lançamentos em aberto com a mesma descrição, vencimento, valor e pessoa. Confirme para criar mesmo assim.";
}
