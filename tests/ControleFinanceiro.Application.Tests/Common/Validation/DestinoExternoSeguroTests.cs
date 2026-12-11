using System.Net;
using ControleFinanceiro.Application.Common.Validation;
using FluentAssertions;

namespace ControleFinanceiro.Application.Tests.Common.Validation;

public sealed class DestinoExternoSeguroTests
{
    [Theory]
    [InlineData("https://api.openai.com/v1")]
    [InlineData("https://api.groq.com/openai/v1/")]
    [InlineData("https://8.8.8.8/v1")]
    [InlineData("https://[2606:4700:4700::1111]/v1")]
    public void UrlHttpsDeHostPublico_DeveSerAceita(string url)
    {
        DestinoExternoSeguro.UrlPermitida(url).Should().BeTrue();
    }

    [Theory]
    [InlineData("http://api.openai.com/v1")]                 // sem TLS
    [InlineData("ftp://api.openai.com/v1")]
    [InlineData("file:///etc/passwd")]
    [InlineData("/v1")]                                      // relativa
    [InlineData("https://localhost/v1")]
    [InlineData("https://LOCALHOST:8443/v1")]
    [InlineData("https://app.localhost/v1")]
    [InlineData("https://127.0.0.1/v1")]
    [InlineData("https://127.1/v1")]
    [InlineData("https://2130706433/v1")]                    // 127.0.0.1 em decimal
    [InlineData("https://0.0.0.0/v1")]
    [InlineData("https://10.0.0.5/v1")]
    [InlineData("https://172.16.0.1/v1")]
    [InlineData("https://172.31.255.254/v1")]
    [InlineData("https://192.168.1.10/v1")]
    [InlineData("https://100.64.0.1/v1")]                    // CGNAT
    [InlineData("https://169.254.169.254/latest/meta-data")] // metadata de nuvem
    [InlineData("https://[::1]/v1")]
    [InlineData("https://[::]/v1")]
    [InlineData("https://[fe80::1]/v1")]
    [InlineData("https://[fd00::1]/v1")]
    [InlineData("https://[::ffff:10.0.0.1]/v1")]             // IPv4 mapeado
    [InlineData("https://[::ffff:169.254.169.254]/v1")]
    [InlineData("https://[64:ff9b::a00:1]/v1")]              // NAT64 de 10.0.0.1
    [InlineData("https://postgres.railway.internal/v1")]
    [InlineData("https://metadata.google.internal/v1")]
    [InlineData("https://impressora.local/v1")]
    [InlineData("https://postgres/v1")]                      // nome de rótulo único
    [InlineData("https://usuario:senha@api.openai.com/v1")]  // credenciais na URL
    public void UrlInseguraOuInterna_DeveSerRecusada(string url)
    {
        DestinoExternoSeguro.UrlPermitida(url).Should().BeFalse();
    }

    [Theory]
    [InlineData("8.8.8.8", true)]
    [InlineData("172.32.0.1", true)]
    [InlineData("2606:4700:4700::1111", true)]
    [InlineData("127.0.0.1", false)]
    [InlineData("10.1.2.3", false)]
    [InlineData("172.20.0.1", false)]
    [InlineData("192.168.0.1", false)]
    [InlineData("169.254.169.254", false)]
    [InlineData("100.100.100.200", false)]
    [InlineData("198.18.0.1", false)]
    [InlineData("224.0.0.1", false)]
    [InlineData("255.255.255.255", false)]
    [InlineData("::1", false)]
    [InlineData("fe80::1", false)]
    [InlineData("fc00::1", false)]
    [InlineData("::ffff:192.168.0.1", false)]
    public void EnderecoPublico_DeveClassificarFaixasReservadas(string ip, bool esperado)
    {
        DestinoExternoSeguro.EnderecoPublico(IPAddress.Parse(ip)).Should().Be(esperado);
    }
}
