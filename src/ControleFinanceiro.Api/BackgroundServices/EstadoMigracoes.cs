namespace ControleFinanceiro.Api.BackgroundServices;

/// <summary>
/// Portão que os workers aguardam antes da primeira iteração. As migrations rodam em segundo
/// plano depois do <c>ApplicationStarted</c> (para o healthcheck responder logo); sem este portão
/// os workers consultavam colunas ainda inexistentes logo após um deploy com migration nova.
/// </summary>
public sealed class EstadoMigracoes
{
    private readonly TaskCompletionSource _concluidas = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Estado já liberado, para ambientes que não aplicam migrations na inicialização.</summary>
    public static EstadoMigracoes JaConcluidas()
    {
        var estado = new EstadoMigracoes();
        estado.Liberar();
        return estado;
    }

    public Task AguardarAsync(CancellationToken cancellationToken) => _concluidas.Task.WaitAsync(cancellationToken);

    /// <summary>Libera os workers. Chamado ao fim da tentativa de migration, com sucesso ou não.</summary>
    public void Liberar() => _concluidas.TrySetResult();
}
