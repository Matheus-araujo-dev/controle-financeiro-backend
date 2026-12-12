using System.Net;
using System.Net.Http.Headers;
using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Application.FinanceAI;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace ControleFinanceiro.Api.Tests.FinanceAI;

/// <summary>SEG-08: anexos do agente acima do limite são recusados antes de chegar ao modelo.</summary>
public sealed class AgenteAnexoLimiteTests
{
    private sealed class AgenteEspiao : IFinanceAgentService
    {
        public int Chamadas { get; private set; }

        public Task<AgentResponse> ProcessarAsync(AgentRequest request, CancellationToken cancellationToken)
        {
            Chamadas++;
            return Task.FromResult(new AgentResponse("ok", Guid.NewGuid(), 0));
        }

        public Task<AgentResponse> ProcessarStreamAsync(
            AgentRequest request, Func<AgentStreamEvent, Task> onEvent, CancellationToken cancellationToken) =>
            ProcessarAsync(request, cancellationToken);
    }

    private static MultipartFormDataContent Formulario(string nomeArquivo, int tamanho)
    {
        var arquivo = new ByteArrayContent(new byte[tamanho]);
        arquivo.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        return new MultipartFormDataContent
        {
            { new StringContent("lance isso"), "mensagem" },
            { arquivo, "arquivo", nomeArquivo }
        };
    }

    [Theory]
    [InlineData("/api/v1/agente/perguntar-com-arquivo")]
    [InlineData("/api/v1/agente/perguntar-stream-com-arquivo")]
    public async Task ImagemAcimaDoLimite_Retorna400SemChamarOAgente(string rota)
    {
        var espiao = new AgenteEspiao();
        await using var factory = new CustomWebApplicationFactory(services =>
        {
            services.RemoveAll<IFinanceAgentService>();
            services.AddScoped<IFinanceAgentService>(_ => espiao);
        });
        using var client = factory.CreateClient();

        using var resposta = await client.PostAsync(rota,
            Formulario("foto.png", (int)LimitesAnexoAgente.MaximoImagemOuAudioBytes + 1));

        resposta.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await resposta.Content.ReadAsStringAsync()).Should().Contain("10 MB");
        espiao.Chamadas.Should().Be(0);
    }

    [Fact]
    public async Task ImagemDentroDoLimite_ChegaAoAgente()
    {
        var espiao = new AgenteEspiao();
        await using var factory = new CustomWebApplicationFactory(services =>
        {
            services.RemoveAll<IFinanceAgentService>();
            services.AddScoped<IFinanceAgentService>(_ => espiao);
        });
        using var client = factory.CreateClient();

        using var resposta = await client.PostAsync("/api/v1/agente/perguntar-com-arquivo", Formulario("foto.png", 1024));

        resposta.StatusCode.Should().Be(HttpStatusCode.OK);
        espiao.Chamadas.Should().Be(1);
    }
}
