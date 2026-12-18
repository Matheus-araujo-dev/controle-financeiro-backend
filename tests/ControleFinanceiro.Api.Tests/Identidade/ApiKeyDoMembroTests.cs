using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Contracts.Auth;
using ControleFinanceiro.Domain.Identidade;
using ControleFinanceiro.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ControleFinanceiro.Api.Tests.Identidade;

/// <summary>
/// API key ligada ao membro dono: age como a pessoa, com o papel atual dela na família, e o
/// escopo da chave continua sendo o teto.
/// </summary>
public sealed class ApiKeyDoMembroTests
{
    private const string Rota = "/api/v1/mcp";
    private const string CodigoPermissao = "PERMISSAO";
    private const string MensagemAdmin = "Apenas administradores da família";

    private static StringContent Chamada(string ferramenta, object argumentos) =>
        new(new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = 1,
            ["method"] = "tools/call",
            ["params"] = new JsonObject
            {
                ["name"] = ferramenta,
                ["arguments"] = JsonNode.Parse(System.Text.Json.JsonSerializer.Serialize(argumentos))
            }
        }.ToJsonString(), Encoding.UTF8, "application/json");

    private static async Task<JsonNode> ChamarAsync(HttpClient cliente, string ferramenta, object? argumentos = null)
    {
        var resposta = await cliente.PostAsync(Rota, Chamada(ferramenta, argumentos ?? new { }));
        var corpo = await resposta.Content.ReadAsStringAsync();
        resposta.StatusCode.Should().Be(HttpStatusCode.OK, corpo);
        return JsonNode.Parse(corpo)!["result"]!;
    }

    private static async Task<ApiKeyCriadaResponse> CriarChaveAsync(HttpClient admin, string? escopo = null)
    {
        var resposta = await admin.PostAsJsonAsync("/api/v1/api-keys", new CriarApiKeyRequest("Agente", null, escopo));
        resposta.StatusCode.Should().Be(HttpStatusCode.Created, await resposta.Content.ReadAsStringAsync());
        return (await resposta.Content.ReadFromJsonAsync<ApiKeyCriadaResponse>())!;
    }

    /// <summary>Grava direto no banco uma chave de outro dono (ou sem dono, legado).</summary>
    private static async Task<string> SemearChaveAsync(HostVariasFamilias host, Guid familiaId, Guid? usuarioId)
    {
        var raw = "cfk_" + Convert.ToBase64String(RandomNumberGenerator.GetBytes(48)).Replace('+', '-').Replace('/', '_').TrimEnd('=');
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw)));
        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.DefinirWorkspaceCorrente(familiaId);
        db.ApiKeys.Add(ApiKey.Criar("Agente", hash, raw[..8], familiaId, usuarioId: usuarioId));
        await db.SaveChangesAsync();
        return raw;
    }

    [Fact]
    public async Task ChaveDeAdministrador_CriaReembolsoPeloMcp_EAgeComoODono()
    {
        await using var host = await HostVariasFamilias.CriarAsync();
        var (admin, sessao) = await host.EntrarAsync("ana");
        var chave = await CriarChaveAsync(admin);

        chave.UsuarioId.Should().Be(sessao.Usuario.Id);
        var lista = (await admin.GetFromJsonAsync<List<ApiKeyResponse>>("/api/v1/api-keys"))!;
        lista.Single().UsuarioId.Should().Be(sessao.Usuario.Id);
        lista.Single().UsuarioNome.Should().Be(sessao.Usuario.Nome);

        using var agente = host.ClienteCom(chave.Key);
        var contexto = await ChamarAsync(agente, "carregar_contexto");
        contexto["structuredContent"]!["papel"]!.GetValue<string>().Should().Be(nameof(PapelFamilia.Administrador));

        var reembolso = await ChamarAsync(agente, "criar_reembolso");
        (reembolso["structuredContent"]?["codigo"]?.GetValue<string>()).Should().NotBe(CodigoPermissao, reembolso.ToJsonString());

        // Uso registrado na própria chave, mesmo com o "sub" sendo o do membro.
        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        (await db.ApiKeys.IgnoreQueryFilters().SingleAsync(k => k.Id == chave.Id)).UltimoUsoEmUtc.Should().NotBeNull();
    }

    [Fact]
    public async Task ChaveDeMembro_NaoGerenciaFatura_MasCriaReembolsoComoNaTela()
    {
        await using var host = await HostVariasFamilias.CriarAsync();
        var (admin, sessao) = await host.EntrarAsync("ana");
        var familiaId = sessao.Usuario.Familia.Id;
        var (_, sessaoMembro) = await host.EntrarNaFamiliaAsync(admin, familiaId, "bia", "Membro");
        var raw = await SemearChaveAsync(host, familiaId, sessaoMembro.Usuario.Id);

        using var agente = host.ClienteCom(raw);
        var contexto = await ChamarAsync(agente, "carregar_contexto");
        var fatura = await ChamarAsync(agente, "gerenciar_fatura");
        var reembolso = await ChamarAsync(agente, "criar_reembolso");

        contexto["structuredContent"]!["papel"]!.GetValue<string>().Should().Be(nameof(PapelFamilia.Membro));
        fatura["isError"]!.GetValue<bool>().Should().BeTrue();
        fatura["structuredContent"]!["erro"]!.GetValue<string>().Should().StartWith(MensagemAdmin);
        // Reembolso é permitido ao Membro na tela/API, então o MCP também não recusa por papel.
        reembolso["structuredContent"]!.ToJsonString().Should().NotContain(MensagemAdmin);
    }

    [Fact]
    public async Task DonoRemovidoDaFamilia_ChaveRetorna401()
    {
        await using var host = await HostVariasFamilias.CriarAsync();
        var (admin, sessao) = await host.EntrarAsync("ana");
        var familiaId = sessao.Usuario.Familia.Id;
        var (_, sessaoMembro) = await host.EntrarNaFamiliaAsync(admin, familiaId, "bia", "Membro");
        var raw = await SemearChaveAsync(host, familiaId, sessaoMembro.Usuario.Id);

        using (var scope = host.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await db.MembrosFamilia.IgnoreQueryFilters()
                .Where(m => m.FamiliaId == familiaId && m.UsuarioId == sessaoMembro.Usuario.Id)
                .ExecuteDeleteAsync();
        }

        using var agente = host.ClienteCom(raw);
        (await agente.GetAsync("/api/v1/familias")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task ChaveDeLeitura_DeAdministrador_NaoGrava()
    {
        await using var host = await HostVariasFamilias.CriarAsync();
        var (admin, _) = await host.EntrarAsync("ana");
        var chave = await CriarChaveAsync(admin, "Leitura");

        using var agente = host.ClienteCom(chave.Key);
        var contexto = await ChamarAsync(agente, "carregar_contexto");
        var reembolso = await ChamarAsync(agente, "criar_reembolso");
        var rest = await agente.PostAsJsonAsync("/api/v1/pessoas", new { nome = "Fulano" });

        contexto["structuredContent"]!["papel"]!.GetValue<string>().Should().Be(nameof(PapelFamilia.Visualizador));
        reembolso["isError"]!.GetValue<bool>().Should().BeTrue();
        rest.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task ChaveLegada_SemDono_ContinuaComoMembroSemAdmin()
    {
        await using var host = await HostVariasFamilias.CriarAsync();
        var (_, sessao) = await host.EntrarAsync("ana");
        var raw = await SemearChaveAsync(host, sessao.Usuario.Familia.Id, null);

        using var agente = host.ClienteCom(raw);
        var contexto = await ChamarAsync(agente, "carregar_contexto");
        var fatura = await ChamarAsync(agente, "gerenciar_fatura");

        contexto["structuredContent"]!["papel"]!.GetValue<string>().Should().Be(nameof(PapelFamilia.Membro));
        fatura["structuredContent"]!["erro"]!.GetValue<string>().Should().StartWith(MensagemAdmin);
    }

    [Fact]
    public async Task ChaveDeApiKey_NaoCriaOutraChave()
    {
        await using var host = await HostVariasFamilias.CriarAsync();
        var (admin, _) = await host.EntrarAsync("ana");
        var chave = await CriarChaveAsync(admin);

        using var agente = host.ClienteCom(chave.Key);
        var resposta = await agente.PostAsJsonAsync("/api/v1/api-keys", new CriarApiKeyRequest("Outra", null, null));

        resposta.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }
}
