using ControleFinanceiro.Api.Configuration;
using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.FinanceAI;
using ControleFinanceiro.Domain.FinanceAI;
using ControleFinanceiro.Domain.Identidade;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace ControleFinanceiro.Api.Tests.FinanceAI;

/// <summary>INT-40: o id da mensagem é gravado antes do processamento; o reenvio do webhook é duplicata.</summary>
public sealed class WhatsappMensagemDuplicadaTests
{
    private const string Telefone = "5531977776666";

    private sealed class AgenteEspiao : IFinanceAgentService
    {
        public int Chamadas;
        public bool Falhar;

        public Task<AgentResponse> ProcessarAsync(AgentRequest request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref Chamadas);
            if (Falhar) throw new InvalidOperationException("modelo indisponível");
            return Task.FromResult(new AgentResponse("ok", Guid.NewGuid(), 0));
        }

        public Task<AgentResponse> ProcessarStreamAsync(
            AgentRequest request, Func<AgentStreamEvent, Task> onEvent, CancellationToken cancellationToken) =>
            ProcessarAsync(request, cancellationToken);
    }

    private static WhatsappMensagemRequest Mensagem(string id) =>
        new(Telefone, "texto", "gastei 10 no mercado", null, null, id, DateTimeOffset.UtcNow);

    private static async Task<WhatsappMensagemResponse?> ProcessarAsync(CustomWebApplicationFactory factory, string id)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IWhatsappMensagemService>()
            .ProcessarAsync(Mensagem(id), CancellationToken.None);
    }

    private static async Task SemearVinculoAsync(CustomWebApplicationFactory factory)
    {
        var familiaId = factory.Services.GetRequiredService<IOptions<AuthOptions>>().Value.DevelopmentFamiliaId;
        using var scope = factory.Services.CreateWorkspaceScope();
        var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
        var usuario = Usuario.Criar("sub-wpp-dup", "wpp-dup@test.local", "Usuário WhatsApp", null);
        db.Usuarios.Add(usuario);
        var wup = WhatsappUsuario.Criar(familiaId, usuario.Id, Telefone);
        wup.Verificar(DateTimeOffset.UtcNow);
        db.WhatsappUsuarios.Add(wup);
        await db.SaveChangesAsync(CancellationToken.None);
    }

    private static async Task<int> RegistrosAsync(CustomWebApplicationFactory factory, string id)
    {
        using var scope = factory.Services.CreateWorkspaceScope();
        return await scope.ServiceProvider.GetRequiredService<IAppDbContext>().WhatsappMensagensRecebidas
            .IgnoreQueryFilters().CountAsync(x => x.ExternalMessageId == id);
    }

    [Fact]
    public async Task MensagemJaRecebida_NaoChamaOAgenteDeNovo_EFalhaLiberaOReenvio()
    {
        var espiao = new AgenteEspiao();
        await using var factory = new CustomWebApplicationFactory(services =>
        {
            services.RemoveAll<IFinanceAgentService>();
            services.AddScoped<IFinanceAgentService>(_ => espiao);
        });
        await factory.ResetDatabaseAsync();
        await SemearVinculoAsync(factory);

        (await ProcessarAsync(factory, "wamid-1")).Should().NotBeNull();
        (await ProcessarAsync(factory, "wamid-1")).Should().BeNull();
        espiao.Chamadas.Should().Be(1);
        (await RegistrosAsync(factory, "wamid-1")).Should().Be(1);

        // Entregas simultâneas do mesmo webhook: só uma chega ao agente.
        var simultaneas = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => ProcessarAsync(factory, "wamid-2")));
        simultaneas.Count(x => x is not null).Should().Be(1);
        espiao.Chamadas.Should().Be(2);

        espiao.Falhar = true;
        var falha = () => ProcessarAsync(factory, "wamid-3");
        await falha.Should().ThrowAsync<InvalidOperationException>();
        (await RegistrosAsync(factory, "wamid-3")).Should().Be(0, "a entrega que falhou não pode bloquear o reenvio");
    }

    [Fact]
    public async Task Documento_RecebeRespostaExplicitaSemChamarOAgente()
    {
        // LOG-29: PDF/documento pelo WhatsApp não é lido; a resposta diz o que fazer em vez de uma mensagem genérica.
        var espiao = new AgenteEspiao();
        await using var factory = new CustomWebApplicationFactory(services =>
        {
            services.RemoveAll<IFinanceAgentService>();
            services.AddScoped<IFinanceAgentService>(_ => espiao);
        });
        await factory.ResetDatabaseAsync();
        await SemearVinculoAsync(factory);

        await using var scope = factory.Services.CreateAsyncScope();
        var resposta = await scope.ServiceProvider.GetRequiredService<IWhatsappMensagemService>().ProcessarAsync(
            new WhatsappMensagemRequest(Telefone, "documento", null, "JVBERi0=", "application/pdf", "wamid-doc", DateTimeOffset.UtcNow),
            CancellationToken.None);

        resposta!.Respostas.Should().ContainSingle().Which.Conteudo.Should().Contain("PDF");
        espiao.Chamadas.Should().Be(0);
    }
}
