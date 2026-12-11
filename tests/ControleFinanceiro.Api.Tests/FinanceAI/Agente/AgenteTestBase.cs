using System.Text.Json;
using System.Text.Json.Nodes;
using ControleFinanceiro.Api.Configuration;
using ControleFinanceiro.Api.Tests.Financeiro;
using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Application.FinanceAI.Agente;
using ControleFinanceiro.Application.FinanceAI.Tools;
using ControleFinanceiro.Domain.Identidade;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace ControleFinanceiro.Api.Tests.FinanceAI.Agente;

/// <summary>
/// Executa as ferramentas do agente pelo mesmo pipeline do chat/MCP
/// (IExecutorFerramentas), contra o banco real de testes.
/// </summary>
public abstract class AgenteTestBase(CustomWebApplicationFactory factory) : IClassFixture<CustomWebApplicationFactory>
{
    protected static readonly Guid UsuarioId = Guid.Parse("0b9a43b6-5d4e-4c39-9b2c-1f3f5d6e7a01");

    protected CustomWebApplicationFactory Factory { get; } = factory;

    private protected async Task<(AsyncServiceScope Scope, FinancialFixtureSeed.FixtureIds Fixture)> PrepararAsync()
    {
        await Factory.ResetDatabaseAsync();
        using var client = Factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        return (Factory.Services.CreateWorkspaceAsyncScope(), fixture);
    }

    protected AsyncServiceScope NovoEscopo() => Factory.Services.CreateWorkspaceAsyncScope();

    protected ToolContext Contexto(PapelFamilia papel = PapelFamilia.Administrador) =>
        new(Factory.Services.GetRequiredService<IOptions<AuthOptions>>().Value.DevelopmentFamiliaId, UsuarioId, papel, "Família Teste");

    protected async Task<JsonObject> ChamarAsync(IServiceProvider services, string ferramenta, object argumentos, PapelFamilia papel = PapelFamilia.Administrador)
    {
        var tool = services.GetServices<IFinanceTool>().Single(t => t.Name == ferramenta);
        var executor = services.GetRequiredService<IExecutorFerramentas>();
        var entrada = argumentos as string ?? JsonSerializer.Serialize(argumentos);
        var resultado = await executor.ExecutarAsync(tool, entrada, Contexto(papel), CancellationToken.None);
        return JsonNode.Parse(resultado.Saida)!.AsObject();
    }

    /// <summary>Primeira chamada (resumo) + segunda com o código, como a LLM faria após o "sim".</summary>
    protected async Task<JsonObject> ConfirmarAsync(IServiceProvider services, string ferramenta, object argumentos)
    {
        var resumo = await ChamarAsync(services, ferramenta, argumentos);
        Status(resumo).Should().Be("aguardando_confirmacao", resumo.ToJsonString());

        var comCodigo = JsonSerializer.SerializeToNode(argumentos)!.AsObject();
        comCodigo["confirmacao"] = resumo["confirmacao"]!.GetValue<string>();
        var concluido = await ChamarAsync(services, ferramenta, comCodigo.ToJsonString());
        Status(concluido).Should().Be("concluido", concluido.ToJsonString());
        return concluido;
    }

    protected static string? Status(JsonObject resposta) => resposta["status"]?.GetValue<string>();

    protected static IEnumerable<string> Campos(JsonObject resposta, string lista = "faltando") =>
        resposta[lista]?.AsArray().Select(p => p!["campo"]!.GetValue<string>()) ?? [];

    protected static string? Preenchido(JsonObject resposta, string campo) =>
        resposta["preenchido"]?.AsArray().FirstOrDefault(p => p!["campo"]!.GetValue<string>() == campo)?["valor"]?.GetValue<string>();

    protected static string? Origem(JsonObject resposta, string campo) =>
        resposta["preenchido"]?.AsArray().FirstOrDefault(p => p!["campo"]!.GetValue<string>() == campo)?["origem"]?.GetValue<string>();
}
