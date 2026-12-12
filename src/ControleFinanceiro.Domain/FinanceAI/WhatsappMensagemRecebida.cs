using ControleFinanceiro.SharedKernel.Common;

namespace ControleFinanceiro.Domain.FinanceAI;

/// <summary>
/// INT-40: registro da entrega de uma mensagem do WhatsApp, gravado antes de processá-la. O índice
/// único em <see cref="ExternalMessageId"/> faz o reenvio do mesmo webhook (timeout do bridge)
/// ser reconhecido como duplicata enquanto a primeira entrega ainda está sendo processada.
/// </summary>
public sealed class WhatsappMensagemRecebida : TenantEntity
{
    public const int TamanhoMaximoId = 255;

    private WhatsappMensagemRecebida()
    {
    }

    public string ExternalMessageId { get; private set; } = string.Empty;

    public static WhatsappMensagemRecebida Registrar(string externalMessageId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(externalMessageId);
        if (externalMessageId.Length > TamanhoMaximoId)
            throw new ArgumentException("Identificador da mensagem longo demais.", nameof(externalMessageId));

        return new WhatsappMensagemRecebida { ExternalMessageId = externalMessageId };
    }
}
