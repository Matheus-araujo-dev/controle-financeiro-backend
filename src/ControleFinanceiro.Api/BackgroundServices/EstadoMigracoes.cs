namespace ControleFinanceiro.Api.BackgroundServices;

/// <summary>
/// Estado das migrations aplicadas na inicialização. As migrations rodam em segundo plano depois
/// do <c>ApplicationStarted</c>; até elas terminarem com sucesso os workers não começam e o health
/// check de prontidão (<c>/health/ready</c>) responde indisponível, para que a hospedagem não
/// promova uma versão cujo schema ainda não existe (ARQ-08).
/// </summary>
public sealed class EstadoMigracoes
{
    private readonly TaskCompletionSource _concluidas = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public SituacaoMigracoes Situacao { get; private set; } = SituacaoMigracoes.EmAndamento;

    /// <summary>Estado já concluído, para ambientes que não aplicam migrations na inicialização.</summary>
    public static EstadoMigracoes JaConcluidas()
    {
        var estado = new EstadoMigracoes();
        estado.Liberar();
        return estado;
    }

    /// <summary>Completa só quando as migrations foram aplicadas com sucesso.</summary>
    public Task AguardarAsync(CancellationToken cancellationToken) => _concluidas.Task.WaitAsync(cancellationToken);

    /// <summary>Migrations aplicadas (ou nenhuma pendente): libera os workers e a prontidão.</summary>
    public void Liberar()
    {
        Situacao = SituacaoMigracoes.Concluidas;
        _concluidas.TrySetResult();
    }

    /// <summary>Migrations falharam: os workers continuam bloqueados e a prontidão fica indisponível.</summary>
    public void RegistrarFalha() => Situacao = SituacaoMigracoes.Falharam;
}

public enum SituacaoMigracoes
{
    EmAndamento,
    Concluidas,
    Falharam
}
