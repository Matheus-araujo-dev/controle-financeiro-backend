using System.Text.RegularExpressions;
using ControleFinanceiro.Application.FinanceAI;

namespace ControleFinanceiro.Api.Tests.FinanceAI;

/// <summary>Bridge de WhatsApp em memória: guarda o que o backend mandaria enviar.</summary>
internal sealed class WhatsappOutboundFalso : IWhatsappOutboundService
{
    public List<(string Telefone, string Texto)> Enviadas { get; } = [];

    public int ConsultasQr { get; private set; }

    public Task EnviarAsync(string telefone, string texto, CancellationToken cancellationToken)
    {
        Enviadas.Add((telefone, texto));
        return Task.CompletedTask;
    }

    public Task EnviarMidiaAsync(string telefone, string tipo, string base64Content, string mimeType, string? nomeArquivo, string? legenda, CancellationToken cancellationToken) =>
        Task.CompletedTask;

    public Task<WhatsappBridgeQrResponse> ObterQrAsync(CancellationToken cancellationToken)
    {
        ConsultasQr++;
        return Task.FromResult(new WhatsappBridgeQrResponse("qr", "data:image/png;base64,QRSECRETO"));
    }

    /// <summary>Código de seis dígitos da última mensagem enviada ao número.</summary>
    public string UltimoCodigo(string telefone) =>
        Regex.Match(Enviadas.Last(e => e.Telefone == telefone).Texto, @"\b\d{6}\b").Value;
}
