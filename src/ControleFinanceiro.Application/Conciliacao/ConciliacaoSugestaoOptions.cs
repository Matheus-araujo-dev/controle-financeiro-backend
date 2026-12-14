namespace ControleFinanceiro.Application.Conciliacao;

/// <summary>
/// Limites das sugestões automáticas no envio da fatura. O modelo de linguagem só recebe os itens
/// que memória e histórico não resolveram e nunca segura o envio além de <see cref="LimiteNoEnvio"/>.
/// </summary>
public sealed class ConciliacaoSugestaoOptions
{
    public TimeSpan LimiteNoEnvio { get; set; } = TimeSpan.FromSeconds(8);
}
