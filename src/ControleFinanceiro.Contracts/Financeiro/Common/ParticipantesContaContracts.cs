namespace ControleFinanceiro.Contracts.Financeiro.Common;

/// <summary>
/// Como um lançamento com 2+ responsáveis é gravado: uma conta por pessoa (comportamento histórico)
/// ou uma conta única com as cotas de cada participante.
/// </summary>
public enum ModoDivisaoConta
{
    ContaPorPessoa = 1,
    ContaUnica = 2
}

/// <summary>Cota de um participante na edição de uma conta única.</summary>
public sealed record ParticipanteContaRequest(Guid PessoaId, decimal Valor);

/// <summary>Cota gravada de um participante de uma conta única.</summary>
public sealed record ParticipanteContaResponse(Guid PessoaId, string Nome, decimal Valor, decimal Percentual);
