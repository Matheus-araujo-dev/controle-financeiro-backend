using System.Net;
using Microsoft.AspNetCore.HttpOverrides;

namespace ControleFinanceiro.Api.Configuration;

/// <summary>
/// Proxies de borda à frente da API (ARQ-01 do frontend). Com o rewrite same-origin da Vercel, a
/// requisição passa pela Vercel e pela borda da hospedagem: são 2 saltos. Sem redes conhecidas, qualquer
/// remetente imediato é aceito (a API só é alcançável pela borda da hospedagem); com redes/proxies
/// configurados, só eles podem declarar o IP do cliente.
/// </summary>
public sealed class ProxyReversoOptions
{
    public const string SectionName = "ProxyReverso";

    /// <summary>Quantos valores de X-Forwarded-For (da direita para a esquerda) são confiáveis.</summary>
    public int MaximoSaltos { get; init; } = 1;

    /// <summary>Redes (CIDR) dos proxies confiáveis, ex.: "10.0.0.0/8".</summary>
    public string[] RedesConhecidas { get; init; } = [];

    /// <summary>IPs dos proxies confiáveis.</summary>
    public string[] ProxiesConhecidos { get; init; } = [];

    public ForwardedHeadersOptions CriarOpcoes()
    {
        if (MaximoSaltos is < 1 or > 5)
            throw new InvalidOperationException($"{SectionName}:MaximoSaltos deve ficar entre 1 e 5.");

        var opcoes = new ForwardedHeadersOptions
        {
            ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto,
            ForwardLimit = MaximoSaltos
        };
        opcoes.KnownIPNetworks.Clear();
        opcoes.KnownProxies.Clear();

        foreach (var rede in RedesConhecidas.Where(r => !string.IsNullOrWhiteSpace(r)))
        {
            if (!System.Net.IPNetwork.TryParse(rede.Trim(), out var ipNetwork))
                throw new InvalidOperationException($"{SectionName}:RedesConhecidas tem um valor inválido: '{rede}'.");
            opcoes.KnownIPNetworks.Add(ipNetwork);
        }

        foreach (var proxy in ProxiesConhecidos.Where(p => !string.IsNullOrWhiteSpace(p)))
        {
            if (!IPAddress.TryParse(proxy.Trim(), out var ip))
                throw new InvalidOperationException($"{SectionName}:ProxiesConhecidos tem um valor inválido: '{proxy}'.");
            opcoes.KnownProxies.Add(ip);
        }

        return opcoes;
    }
}
