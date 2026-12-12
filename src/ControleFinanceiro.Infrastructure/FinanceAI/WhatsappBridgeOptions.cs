namespace ControleFinanceiro.Infrastructure.FinanceAI;

public sealed class WhatsappBridgeOptions
{
    public const string SectionName = "WhatsappBridge";

    public string ApiKey { get; set; } = string.Empty;

    /// <summary>
    /// Segredo da assinatura HMAC das chamadas do bridge (igual a HMAC_SECRET no bridge).
    /// </summary>
    public string HmacSecret { get; set; } = string.Empty;

    /// <summary>
    /// Fase final da migração da assinatura (INF-04). false (transição): sem segredo, as
    /// chamadas são aceitas com aviso no log, e com segredo a assinatura antiga (só do corpo)
    /// ainda é aceita quando o bridge não manda a nova. true: segredo obrigatório (503 sem
    /// ele) e só a assinatura com timestamp e nonce é aceita.
    /// </summary>
    public bool AssinaturaObrigatoria { get; set; }

    /// <summary>Diferença máxima, em segundos, entre o timestamp assinado e o relógio do servidor.</summary>
    public int JanelaAssinaturaSegundos { get; set; } = 300;

    /// <summary>URL do servidor outbound do bridge Node.js (porta 3001 por padrão).</summary>
    public string OutboundUrl { get; set; } = "http://localhost:3001";

    /// <summary>
    /// E-mails que podem ler o QR de pareamento da bridge (um WhatsApp para a
    /// instalação inteira). Vazio: qualquer administrador de família pode.
    /// Em produção: WhatsappBridge__EmailsAdministradores__0=dono@exemplo.com.
    /// </summary>
    public List<string> EmailsAdministradores { get; set; } = [];
}
