using ControleFinanceiro.SharedKernel.Common;

namespace ControleFinanceiro.Domain.FinanceAI;

/// <summary>
/// Confirmação pendente de uma escrita do agente (SEG-12). O código entregue ao modelo é
/// aleatório, vale só para a mesma ferramenta, família, usuário e dados (impressão), expira
/// e é de uso único; e não confirma no mesmo turno em que foi emitido — o "sim" precisa vir
/// numa mensagem nova do usuário.
/// </summary>
public sealed class ConfirmacaoAgente : TenantEntity
{
    public static readonly TimeSpan Validade = TimeSpan.FromMinutes(15);

    private ConfirmacaoAgente() { }

    public Guid UsuarioId { get; private set; }

    public string Ferramenta { get; private set; } = string.Empty;

    /// <summary>SHA-256 do código (o código em si só existe na resposta ao modelo).</summary>
    public string CodigoHash { get; private set; } = string.Empty;

    /// <summary>SHA-256 de ferramenta, família, usuário e dados canonizados.</summary>
    public string Impressao { get; private set; } = string.Empty;

    /// <summary>Turno (mensagem do usuário, ou chamada MCP) em que o código foi emitido.</summary>
    public Guid TurnoId { get; private set; }

    public DateTime ExpiraEmUtc { get; private set; }

    public DateTime? ConsumidaEmUtc { get; private set; }

    public static ConfirmacaoAgente Emitir(
        Guid familiaId,
        Guid usuarioId,
        string ferramenta,
        string codigoHash,
        string impressao,
        Guid turnoId,
        DateTime agoraUtc)
    {
        if (string.IsNullOrWhiteSpace(ferramenta))
            throw new ArgumentException("Ferramenta é obrigatória.", nameof(ferramenta));
        if (string.IsNullOrWhiteSpace(codigoHash))
            throw new ArgumentException("Código é obrigatório.", nameof(codigoHash));
        if (string.IsNullOrWhiteSpace(impressao))
            throw new ArgumentException("Impressão dos dados é obrigatória.", nameof(impressao));

        var confirmacao = new ConfirmacaoAgente
        {
            UsuarioId = usuarioId,
            Ferramenta = ferramenta,
            CodigoHash = codigoHash,
            Impressao = impressao,
            TurnoId = turnoId,
            ExpiraEmUtc = agoraUtc.Add(Validade)
        };
        confirmacao.AtribuirFamilia(familiaId);
        return confirmacao;
    }
}
