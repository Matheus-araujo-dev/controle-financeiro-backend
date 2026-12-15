namespace ControleFinanceiro.Application.Common.Persistence;

/// <summary>
/// Executa uma escrita sem gravá-la (transação com rollback no fim), para validar a
/// operação inteira — mesmas regras e bloqueios do AppService da tela — antes de pedir a
/// confirmação do usuário. Só é seguro para operações cujos efeitos são todos no banco:
/// efeito externo (LLM, arquivo, envio) não é desfeito pelo rollback.
/// </summary>
public interface ISimulacaoEscrita
{
    Task<T> ExecutarSemGravarAsync<T>(Func<Task<T>> operation, CancellationToken cancellationToken);
}
