using System.Net.Http.Json;
using ControleFinanceiro.Api.Configuration;
using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Contracts.Agente;
using ControleFinanceiro.Domain.FinanceAI;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace ControleFinanceiro.Api.Tests.FinanceAI;

/// <summary>LOG-27: a lista de conversas traz a contagem real de mensagens.</summary>
public sealed class AgenteConversasListaTests(CustomWebApplicationFactory factory) : IClassFixture<CustomWebApplicationFactory>
{
    [Fact]
    public async Task ListarConversas_PreencheTotalDeMensagens()
    {
        await factory.ResetDatabaseAsync();
        var usuarioId = Guid.NewGuid();
        var familiaId = factory.Services.GetRequiredService<IOptions<AuthOptions>>().Value.DevelopmentFamiliaId;

        await using (var scope = factory.Services.CreateWorkspaceAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
            var conversa = AiConversa.Criar(familiaId, usuarioId, CanalAi.Web);
            conversa.AdicionarMensagem("user", "oi");
            conversa.AdicionarMensagem("assistant", "olá");
            conversa.AdicionarMensagem("user", "tudo bem?");
            db.AiConversas.Add(conversa);
            await db.SaveChangesAsync();
        }

        using var client = factory.CreateAuthenticatedClient(usuarioId.ToString());
        var lista = await client.GetFromJsonAsync<ConversaResumoResponse[]>("/api/v1/agente/conversas");

        lista.Should().ContainSingle().Which.TotalMensagens.Should().Be(3);
    }
}
