using ControleFinanceiro.Application.Financeiro.Investimentos;
using ControleFinanceiro.Contracts.Financeiro.Investimentos;
using FluentAssertions;
using Microsoft.Extensions.Caching.Memory;

namespace ControleFinanceiro.Application.Tests.Financeiro;

/// <summary>LOG-25: falha total do BCB não fica 6 horas em cache.</summary>
public sealed class IndicadoresBcbCacheTests
{
    private sealed class ClienteFalso(params IndicadoresBcbResponse[] respostas) : IIndicadoresBcbClient
    {
        private readonly Queue<IndicadoresBcbResponse> _respostas = new(respostas);
        public int Chamadas { get; private set; }

        public Task<IndicadoresBcbResponse> ObterAsync(CancellationToken cancellationToken)
        {
            Chamadas++;
            return Task.FromResult(_respostas.Dequeue());
        }
    }

    [Fact]
    public async Task TudoNulo_NaoEhCacheado()
    {
        var cliente = new ClienteFalso(
            new IndicadoresBcbResponse(null, null, null, DateTime.UtcNow),
            new IndicadoresBcbResponse(10.5m, 10.4m, 4.1m, DateTime.UtcNow));
        var servico = new IndicadoresBcbService(cliente, new MemoryCache(new MemoryCacheOptions()));

        (await servico.ObterAsync(CancellationToken.None)).SelicAnual.Should().BeNull();
        (await servico.ObterAsync(CancellationToken.None)).SelicAnual.Should().Be(10.5m);
        (await servico.ObterAsync(CancellationToken.None)).SelicAnual.Should().Be(10.5m);

        cliente.Chamadas.Should().Be(2);
    }
}
