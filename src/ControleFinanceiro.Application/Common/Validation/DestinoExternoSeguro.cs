using System.Net;
using System.Net.Sockets;

namespace ControleFinanceiro.Application.Common.Validation;

/// <summary>
/// Regras para URLs informadas pelo usuário que o servidor vai chamar (SSRF):
/// só https e só destinos públicos. A checagem do texto da URL barra o óbvio
/// ao salvar; quem conecta deve repetir <see cref="EnderecoPublico"/> sobre o
/// IP resolvido, porque um nome público pode apontar para a rede interna.
/// </summary>
public static class DestinoExternoSeguro
{
    private static readonly string[] SufixosInternos = [".localhost", ".local", ".internal", ".lan", ".home.arpa"];

    public static bool UrlPermitida(string? url) =>
        !string.IsNullOrWhiteSpace(url)
        && Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri)
        && UrlPermitida(uri);

    public static bool UrlPermitida(Uri uri)
    {
        if (!uri.IsAbsoluteUri
            || !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
            || !string.IsNullOrEmpty(uri.UserInfo))
        {
            return false;
        }

        return HostPermitido(uri.IdnHost);
    }

    /// <summary>Host literal (IP) ou nome: recusa IPs não públicos e nomes de rede interna.</summary>
    public static bool HostPermitido(string? host)
    {
        if (string.IsNullOrWhiteSpace(host))
            return false;

        var nome = host.Trim().TrimEnd('.').ToLowerInvariant();
        if (nome.Length == 0)
            return false;

        if (IPAddress.TryParse(nome.Trim('[', ']'), out var ip))
            return EnderecoPublico(ip);

        // Nome de rótulo único ("postgres", "localhost") só resolve dentro da rede do servidor.
        if (!nome.Contains('.'))
            return false;

        return !Array.Exists(SufixosInternos, sufixo => nome.EndsWith(sufixo, StringComparison.Ordinal));
    }

    /// <summary>
    /// true só para endereços roteáveis na internet: recusa loopback, redes
    /// privadas, link-local (inclui o endpoint de metadata 169.254.169.254),
    /// CGNAT, multicast e faixas reservadas, em IPv4 e IPv6.
    /// </summary>
    public static bool EnderecoPublico(IPAddress endereco)
    {
        if (endereco.IsIPv4MappedToIPv6)
            endereco = endereco.MapToIPv4();

        if (endereco.AddressFamily == AddressFamily.InterNetwork)
            return Ipv4Publico(endereco.GetAddressBytes());

        if (endereco.AddressFamily != AddressFamily.InterNetworkV6)
            return false;

        if (IPAddress.IsLoopback(endereco)
            || endereco.Equals(IPAddress.IPv6None)
            || endereco.Equals(IPAddress.IPv6Any)
            || endereco.IsIPv6LinkLocal
            || endereco.IsIPv6SiteLocal
            || endereco.IsIPv6UniqueLocal
            || endereco.IsIPv6Multicast)
        {
            return false;
        }

        var b = endereco.GetAddressBytes();

        // Prefixos que embutem um IPv4: compatível (::/96), NAT64 (64:ff9b::/96) e 6to4 (2002::/16).
        var doze = b.AsSpan(0, 12);
        if (doze.SequenceEqual(new byte[12])
            || doze.SequenceEqual(new byte[] { 0x00, 0x64, 0xff, 0x9b, 0, 0, 0, 0, 0, 0, 0, 0 }))
        {
            return Ipv4Publico(b[12..]);
        }

        if (b[0] == 0x20 && b[1] == 0x02)
            return Ipv4Publico(b[2..6]);

        return true;
    }

    private static bool Ipv4Publico(byte[] b) =>
        b[0] switch
        {
            0 or 10 or 127 => false,                       // "esta rede", privada, loopback
            100 => b[1] is < 64 or > 127,                  // 100.64.0.0/10 (CGNAT)
            169 => b[1] != 254,                            // link-local / metadata
            172 => b[1] is < 16 or > 31,                   // privada
            192 => !(b[1] == 168 || (b[1] == 0 && b[2] == 0)), // privada e 192.0.0.0/24
            198 => b[1] is not (18 or 19),                 // 198.18.0.0/15 (benchmark)
            >= 224 => false,                               // multicast, reservada, broadcast
            _ => true
        };
}
