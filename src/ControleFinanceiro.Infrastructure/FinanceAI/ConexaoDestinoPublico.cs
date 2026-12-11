using System.Net;
using System.Net.Sockets;
using ControleFinanceiro.Application.Common.Validation;

namespace ControleFinanceiro.Infrastructure.FinanceAI;

/// <summary>
/// Handler HTTP para URLs definidas pelo usuário: resolve o nome e só conecta
/// se todos os endereços forem públicos, usando exatamente os IPs validados
/// (sem segunda resolução). Vale também para redirecionamentos. O proxy do
/// ambiente é ignorado de propósito: com proxy, a checagem veria o IP do proxy
/// e não o do destino.
/// </summary>
internal static class ConexaoDestinoPublico
{
    public const string MensagemRecusa = "Destino não permitido: o endereço não é público.";

    public static SocketsHttpHandler CriarHandler() => new()
    {
        UseProxy = false,
        ConnectCallback = ConectarAsync
    };

    private static async ValueTask<Stream> ConectarAsync(
        SocketsHttpConnectionContext context,
        CancellationToken cancellationToken)
    {
        var host = context.DnsEndPoint.Host;
        var enderecos = IPAddress.TryParse(host.Trim('[', ']'), out var literal)
            ? [literal]
            : await Dns.GetHostAddressesAsync(host, cancellationToken);

        if (enderecos.Length == 0 || !Array.TrueForAll(enderecos, DestinoExternoSeguro.EnderecoPublico))
            throw new HttpRequestException(MensagemRecusa);

        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(enderecos, context.DnsEndPoint.Port, cancellationToken);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }
}
