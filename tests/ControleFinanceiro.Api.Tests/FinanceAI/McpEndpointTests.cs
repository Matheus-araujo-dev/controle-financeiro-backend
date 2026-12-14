using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using ControleFinanceiro.Api.Mcp;
using ControleFinanceiro.Api.Tests.Financeiro;
using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Contracts.Auth;
using ControleFinanceiro.Domain.Identidade;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ControleFinanceiro.Api.Tests.FinanceAI;

public sealed class McpEndpointTests(CustomWebApplicationFactory factory) : IClassFixture<CustomWebApplicationFactory>
{
    private const string Rota = "/api/v1/mcp";

    private static StringContent Json(string corpo) => new(corpo, Encoding.UTF8, "application/json");

    private static string Chamada(string metodo, object? parametros = null, int id = 1) =>
        new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id,
            ["method"] = metodo,
            ["params"] = parametros is null ? null : JsonNode.Parse(System.Text.Json.JsonSerializer.Serialize(parametros))
        }.ToJsonString();

    private static async Task<JsonNode> LerAsync(HttpResponseMessage resposta)
    {
        resposta.StatusCode.Should().Be(HttpStatusCode.OK, await resposta.Content.ReadAsStringAsync());
        return JsonNode.Parse(await resposta.Content.ReadAsStringAsync())!;
    }

    /// <summary>R2-BE-34: chave de leitura consulta pelo MCP, mas não grava — nem pelo MCP nem pela API.</summary>
    [Fact]
    public async Task ChaveDeLeitura_ConsultaMasNaoGrava()
    {
        await factory.ResetDatabaseAsync();
        using (var admin = factory.CreateClient())
            await FinancialFixtureSeed.CreateAsync(admin);
        using var client = factory.CreateAnonymousClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", await CriarChaveAsync("Leitura"));

        var leitura = await LerAsync(await client.PostAsync(Rota,
            Json(Chamada("tools/call", new { name = "carregar_contexto", arguments = new { } }))));
        var escrita = await LerAsync(await client.PostAsync(Rota,
            Json(Chamada("tools/call", new { name = "criar_lancamento", arguments = new { descricao = "Mercado", valor = 50 } }))));
        var rest = await client.PostAsJsonAsync("/api/v1/pessoas", new { nome = "Fulano" });
        var restLeitura = await client.GetAsync("/api/v1/pessoas");

        leitura["result"]!["isError"]!.GetValue<bool>().Should().BeFalse();
        escrita["result"]!["isError"]!.GetValue<bool>().Should().BeTrue(escrita.ToJsonString());
        rest.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        restLeitura.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    private async Task<string> CriarChaveAsync(string? escopo = null)
    {
        using var admin = factory.CreateClient();
        var resposta = await admin.PostAsJsonAsync("/api/v1/api-keys", new CriarApiKeyRequest("Agente MCP", null, escopo));
        resposta.EnsureSuccessStatusCode();
        return (await resposta.Content.ReadFromJsonAsync<ApiKeyCriadaResponse>())!.Key;
    }

    [Fact]
    public async Task SemCredencial_DeveRetornar401()
    {
        using var client = factory.CreateAnonymousClient();

        var resposta = await client.PostAsync(Rota, Json(Chamada("ping")));

        resposta.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Theory]
    [InlineData("2025-03-26", "2025-03-26")]
    [InlineData("2099-01-01", McpServidor.VersaoProtocoloPadrao)]
    public async Task Initialize_DeveNegociarVersao(string solicitada, string esperada)
    {
        using var client = factory.CreateClient();

        var corpo = await LerAsync(await client.PostAsync(Rota, Json(Chamada("initialize", new { protocolVersion = solicitada, capabilities = new { } }))));

        corpo["result"]!["protocolVersion"]!.GetValue<string>().Should().Be(esperada);
        corpo["result"]!["serverInfo"]!["name"]!.GetValue<string>().Should().Be("controle-financeiro");
        corpo["result"]!["capabilities"]!["tools"].Should().NotBeNull();
    }

    [Fact]
    public async Task ToolsList_DeveOcultarFerramentasDoChatEAnotarLeitura()
    {
        using var client = factory.CreateClient();

        var corpo = await LerAsync(await client.PostAsync(Rota, Json(Chamada("tools/list"))));
        var ferramentas = corpo["result"]!["tools"]!.AsArray();
        var nomes = ferramentas.Select(f => f!["name"]!.GetValue<string>()).ToList();

        nomes.Should().Contain(["carregar_contexto", "criar_lancamento", "liquidar_lancamento", "criar_transferencia"]);
        nomes.Should().NotContain(McpServidor.FerramentasSomenteChat);
        nomes.Should().BeInAscendingOrder(StringComparer.Ordinal);
        ferramentas.Single(f => f!["name"]!.GetValue<string>() == "carregar_contexto")!["annotations"]!["readOnlyHint"]!.GetValue<bool>().Should().BeTrue();
        var criar = ferramentas.Single(f => f!["name"]!.GetValue<string>() == "criar_lancamento")!;
        criar["annotations"]!["readOnlyHint"]!.GetValue<bool>().Should().BeFalse();

        // CC-04: leitura/escrita vem da lista de permissão das ferramentas, não do prefixo do nome.
        criar["annotations"]!["destructiveHint"]!.GetValue<bool>().Should().BeTrue();
        ferramentas.Single(f => f!["name"]!.GetValue<string>() == "gerar_pdf")!["annotations"]!["readOnlyHint"]!.GetValue<bool>().Should().BeTrue();
        nomes.Should().NotContain("listar_meios_pagamento", "carregar_contexto já traz formas de pagamento e cartões");
        criar["inputSchema"]!["type"]!.GetValue<string>().Should().Be("object");
        criar["inputSchema"]!["properties"]!["confirmacao"].Should().NotBeNull();
    }

    [Fact]
    public async Task ToolsCall_ComApiKeyBearer_DeveExecutarNoWorkspaceDaChave()
    {
        await factory.ResetDatabaseAsync();
        using (var admin = factory.CreateClient())
            await FinancialFixtureSeed.CreateAsync(admin);
        var chave = await CriarChaveAsync();

        using var client = factory.CreateAnonymousClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", chave);
        client.DefaultRequestHeaders.Add("MCP-Protocol-Version", McpServidor.VersaoProtocoloPadrao);

        var corpo = await LerAsync(await client.PostAsync(Rota, Json(Chamada("tools/call", new { name = "carregar_contexto", arguments = new { } }))));

        var resultado = corpo["result"]!;
        resultado["isError"]!.GetValue<bool>().Should().BeFalse();
        resultado["content"]![0]!["type"]!.GetValue<string>().Should().Be("text");
        resultado["structuredContent"]!["contasBancarias"]![0]!["nome"]!.GetValue<string>().Should().Be("Conta operacional");
        resultado["structuredContent"]!["papel"]!.GetValue<string>().Should().Be(nameof(PapelFamilia.Membro));
    }

    [Fact]
    public async Task ToolsCall_ComApiKeyNoHeader_DeveGuiarLancamentoEmDuasEtapas()
    {
        await factory.ResetDatabaseAsync();
        using (var admin = factory.CreateClient())
            await FinancialFixtureSeed.CreateAsync(admin);
        var chave = await CriarChaveAsync();

        using var client = factory.CreateAnonymousClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", chave);

        var corpo = await LerAsync(await client.PostAsync(Rota,
            Json(Chamada("tools/call", new { name = "criar_lancamento", arguments = new { descricao = "Mercado", valor = 50 } }))));

        var estruturado = corpo["result"]!["structuredContent"]!;
        estruturado["status"]!.GetValue<string>().Should().Be("incompleto");
        corpo["result"]!["isError"]!.GetValue<bool>().Should().BeFalse();
    }

    /// <summary>R2-BE-34: o cliente MCP não confirma a própria escrita em chamadas seguidas.</summary>
    [Fact]
    public async Task ToolsCall_ConfirmacaoLogoEmSeguida_NaoExecutaAEscrita()
    {
        await factory.ResetDatabaseAsync();
        FinancialFixtureSeed.FixtureIds fixture;
        using (var admin = factory.CreateClient())
            fixture = await FinancialFixtureSeed.CreateAsync(admin);
        var chave = await CriarChaveAsync();

        using var client = factory.CreateAnonymousClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", chave);

        var resumo = await LerAsync(await client.PostAsync(Rota, Json(Chamada("tools/call",
            new { name = "gerenciar_conta_bancaria", arguments = new { acao = "atualizar", contaBancariaId = fixture.ContaBancariaId, nome = "Renomeada pelo modelo" } }))));
        var pendente = resumo["result"]!["structuredContent"] ?? throw new Xunit.Sdk.XunitException(resumo.ToJsonString());
        (pendente["status"]?.GetValue<string>()).Should().Be("aguardando_confirmacao", resumo.ToJsonString());
        var codigo = pendente["confirmacao"]!.GetValue<string>();

        var seguida = await LerAsync(await client.PostAsync(Rota, Json(Chamada("tools/call",
            new { name = "gerenciar_conta_bancaria", arguments = new { acao = "atualizar", contaBancariaId = fixture.ContaBancariaId, nome = "Renomeada pelo modelo", confirmacao = codigo } }))));
        seguida["result"]!["structuredContent"]!["status"]!.GetValue<string>().Should().Be("aguardando_confirmacao");
        seguida["result"]!["structuredContent"]!["confirmacao"]!.GetValue<string>().Should().Be(codigo);

        using var consulta = factory.Services.CreateWorkspaceScope();
        (await consulta.ServiceProvider.GetRequiredService<ControleFinanceiro.Infrastructure.Persistence.AppDbContext>()
            .ContasBancarias.AsNoTracking().Select(c => c.Nome).ToListAsync()).Should().NotContain("Renomeada pelo modelo");
    }

    [Fact]
    public async Task ToolsCall_ErroDeFerramenta_DeveMarcarIsError()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();

        var corpo = await LerAsync(await client.PostAsync(Rota,
            Json(Chamada("tools/call", new { name = "criar_lancamento", arguments = new { recebedor = new { } } }))));

        corpo["result"].Should().NotBeNull();
        var invalida = await LerAsync(await client.PostAsync(Rota,
            Json(Chamada("tools/call", new { name = "buscar_contas_a_pagar", arguments = new { recebedorId = "Pessoa Inexistente XYZ" } }))));
        invalida["result"]!["isError"]!.GetValue<bool>().Should().BeTrue();
        invalida["result"]!["structuredContent"]!["codigo"]!.GetValue<string>().Should().Be("REFERENCIA_NAO_ENCONTRADA");
    }

    [Theory]
    [InlineData("""{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{}}""", McpCodigosErro.ParametrosInvalidos)]
    [InlineData("""{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"nao_existe"}}""", McpCodigosErro.ParametrosInvalidos)]
    [InlineData("""{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"ler_documento_anexo"}}""", McpCodigosErro.ParametrosInvalidos)]
    [InlineData("""{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"carregar_contexto","arguments":[1]}}""", McpCodigosErro.ParametrosInvalidos)]
    [InlineData("""{"jsonrpc":"2.0","id":1,"method":"desconhecido"}""", McpCodigosErro.MetodoNaoEncontrado)]
    [InlineData("""{"jsonrpc":"1.0","id":1,"method":"ping"}""", McpCodigosErro.RequisicaoInvalida)]
    [InlineData("""{"jsonrpc":"2.0","id":1}""", McpCodigosErro.RequisicaoInvalida)]
    [InlineData("[]", McpCodigosErro.RequisicaoInvalida)]
    [InlineData("{quebrado", McpCodigosErro.ErroParse)]
    public async Task Erros_DevemSeguirJsonRpc(string corpo, int codigo)
    {
        using var client = factory.CreateClient();

        var resposta = await LerAsync(await client.PostAsync(Rota, Json(corpo)));

        resposta["error"]!["code"]!.GetValue<int>().Should().Be(codigo);
    }

    [Fact]
    public async Task Lote_DeveResponderSoAsRequisicoes()
    {
        using var client = factory.CreateClient();
        const string lote = """
            [
              {"jsonrpc":"2.0","method":"notifications/initialized"},
              {"jsonrpc":"2.0","id":"a","method":"ping"},
              {"jsonrpc":"2.0","id":"b","method":"resources/list"},
              {"jsonrpc":"2.0","id":"c","method":"prompts/list"}
            ]
            """;

        var resposta = (await LerAsync(await client.PostAsync(Rota, Json(lote)))).AsArray();

        resposta.Select(r => r!["id"]!.GetValue<string>()).Should().Equal("a", "b", "c");
    }

    [Fact]
    public async Task Lote_AcimaDoLimite_DeveSerRecusado()
    {
        // SEG-15: um lote com dezenas de chamadas contava como uma requisição no rate limit.
        using var client = factory.CreateClient();
        var itens = Enumerable.Range(1, McpServidor.MaximoItensLote + 1)
            .Select(i => $$"""{"jsonrpc":"2.0","id":{{i}},"method":"ping"}""");

        var resposta = await LerAsync(await client.PostAsync(Rota, Json("[" + string.Join(",", itens) + "]")));

        resposta["error"]!["code"]!.GetValue<int>().Should().Be(McpCodigosErro.RequisicaoInvalida);
    }

    [Fact]
    public void LimiteDeChamadas_ContaCadaChamadaPorCredencial()
    {
        using var limite = new McpLimiteChamadas(chamadasPorMinuto: 3);

        Enumerable.Range(0, 3).Select(_ => limite.TentarConsumir("familia:chave-a")).ToList().Should().AllBeEquivalentTo(true);
        limite.TentarConsumir("familia:chave-a").Should().BeFalse();
        limite.TentarConsumir("familia:chave-b").Should().BeTrue("o limite é por credencial");
    }

    [Fact]
    public async Task Notificacao_DeveRetornar202()
    {
        using var client = factory.CreateClient();

        var resposta = await client.PostAsync(Rota, Json("""{"jsonrpc":"2.0","method":"notifications/initialized"}"""));

        resposta.StatusCode.Should().Be(HttpStatusCode.Accepted);
    }

    [Fact]
    public async Task Transporte_DeveValidarMetodoTipoOrigemEVersao()
    {
        using var client = factory.CreateClient();

        var get = await client.GetAsync(Rota);
        get.StatusCode.Should().Be(HttpStatusCode.MethodNotAllowed);
        get.Content.Headers.Allow.Should().Contain("POST");

        (await client.PostAsync(Rota, new StringContent(Chamada("ping"), Encoding.UTF8, "text/plain")))
            .StatusCode.Should().Be(HttpStatusCode.UnsupportedMediaType);

        using var origem = new HttpRequestMessage(HttpMethod.Post, Rota) { Content = Json(Chamada("ping")) };
        origem.Headers.Add("Origin", "https://site-malicioso.example");
        (await client.SendAsync(origem)).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        using var versao = new HttpRequestMessage(HttpMethod.Post, Rota) { Content = Json(Chamada("ping")) };
        versao.Headers.Add("MCP-Protocol-Version", "1999-01-01");
        (await client.SendAsync(versao)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Theory]
    [InlineData("Administrador", PapelFamilia.Administrador)]
    [InlineData("visualizador", PapelFamilia.Visualizador)]
    [InlineData("Agente", PapelFamilia.Membro)]
    [InlineData(null, PapelFamilia.Membro)]
    [InlineData("99", PapelFamilia.Membro)]
    public void PapelDaCredencial_DeveMapearComSeguranca(string? papel, PapelFamilia esperado) =>
        McpServidor.PapelDaCredencial(papel).Should().Be(esperado);
}
