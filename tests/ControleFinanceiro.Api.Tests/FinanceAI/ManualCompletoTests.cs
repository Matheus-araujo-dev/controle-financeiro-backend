using System.Text;
using System.Text.Json.Nodes;
using ControleFinanceiro.Api.Mcp;
using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Application.FinanceAI.Agente;
using ControleFinanceiro.Application.FinanceAI.Manual;
using ControleFinanceiro.Application.FinanceAI.Tools;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;

namespace ControleFinanceiro.Api.Tests.FinanceAI;

/// <summary>
/// Manual completo: o catálogo versionado é igual ao gerado das ferramentas registradas, e todo
/// cliente MCP recebe o manual — diretiva nas instruções do initialize, recurso manual://completo
/// (resources/list e resources/read) e a ferramenta consultar_manual por partes.
/// </summary>
public sealed class ManualCompletoTests(CustomWebApplicationFactory factory) : IClassFixture<CustomWebApplicationFactory>
{
    private const string Rota = "/api/v1/mcp";

    private List<IFinanceTool> FerramentasMcp()
    {
        using var scope = factory.Services.CreateScope();
        return scope.ServiceProvider.GetServices<IFinanceTool>()
            .Where(f => !McpServidor.FerramentasSomenteChat.Contains(f.Name))
            .ToList();
    }

    private static string CaminhoFonte()
    {
        var raiz = new DirectoryInfo(AppContext.BaseDirectory);
        while (raiz is not null && !File.Exists(Path.Combine(raiz.FullName, "ControleFinanceiro.sln")))
            raiz = raiz.Parent;
        raiz.Should().NotBeNull("o teste roda a partir do checkout do backend");
        return Path.Combine(raiz!.FullName, "src", "ControleFinanceiro.Application", "FinanceAI", "Manual", "ManualCompleto.md");
    }

    [Fact]
    public void CatalogoVersionado_DeveSerIgualAoGeradoDasFerramentas()
    {
        var esperado = ManualCompleto.ComCatalogo(ManualCompleto.Texto, ManualCompleto.GerarCatalogo(FerramentasMcp()));
        if (Environment.GetEnvironmentVariable("CF_UPDATE_MANUAL") == "1")
        {
            var caminho = CaminhoFonte();
            var fonte = File.ReadAllText(caminho, Encoding.UTF8).Replace("\r\n", "\n", StringComparison.Ordinal);
            File.WriteAllText(caminho, ManualCompleto.ComCatalogo(fonte, ManualCompleto.GerarCatalogo(FerramentasMcp())), new UTF8Encoding(false));
            return;
        }

        ManualCompleto.Texto.Should().Be(esperado,
            "o catálogo do manual completo é gerado das ferramentas: rode os testes com CF_UPDATE_MANUAL=1 e revise o diff");
    }

    [Fact]
    public void Manual_DeveCitarTodaFerramentaDoMcpEAsSecoesObrigatorias()
    {
        var texto = ManualCompleto.Texto;
        foreach (var ferramenta in FerramentasMcp())
            texto.Should().Contain($"#### `{ferramenta.Name}`", ferramenta.Name);

        texto.Should().Contain("## Visão geral").And.Contain("## Entidades").And.Contain("## Status e transições")
            .And.Contain("## Regras de negócio").And.Contain("## Fluxos passo a passo").And.Contain("## Endpoints REST")
            .And.Contain("## Catálogo das ferramentas MCP").And.Contain("## Erros comuns").And.Contain("## Boas práticas para LLMs");
    }

    [Fact]
    public void Partes_DevemCobrirOManualInteiroECaberNaSaidaDaFerramenta()
    {
        var partes = ManualCompleto.Partes(ConsultarManualTool.TamanhoParteManualCompleto);

        partes.Should().HaveCountGreaterThan(1);
        string.Join("\n", partes.Select(p => p.Conteudo)).Replace("\n", string.Empty, StringComparison.Ordinal)
            .Should().Be(ManualCompleto.Texto.Replace("\n", string.Empty, StringComparison.Ordinal));
        foreach (var parte in partes)
        {
            parte.Conteudo.Length.Should().BeLessThanOrEqualTo(ConsultarManualTool.TamanhoParteManualCompleto);
            ConsultarManualTool.ParteManualCompleto(parte.Numero.ToString(System.Globalization.CultureInfo.InvariantCulture))
                .Length.Should().BeLessThanOrEqualTo(ExecutorFerramentas.MaximoCaracteresSaida, $"parte {parte.Numero}");
        }
    }

    [Fact]
    public void Partes_BlocoMaiorQueOTeto_DeveSerCortadoPorLinha()
    {
        var texto = "# T\n\n## A\n" + string.Join("\n", Enumerable.Repeat(new string('x', 150), 10)) + "\n" + new string('y', 450) + "\n## B\nfim";

        var partes = ManualCompleto.Partes(texto, 300);

        partes.Should().OnlyContain(p => p.Conteudo.Length <= 300);
        string.Concat(partes.Select(p => p.Conteudo)).Replace("\n", string.Empty, StringComparison.Ordinal)
            .Should().Be(texto.Replace("\n", string.Empty, StringComparison.Ordinal));
        partes.SelectMany(p => p.Titulos).Should().Contain(["A", "B"]);
    }

    [Fact]
    public void ComCatalogo_SemMarcadores_DeveFalhar()
    {
        var acao = () => ManualCompleto.ComCatalogo("# sem marcadores", "x");

        acao.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void RebaixarTitulos_NaoMexeEmCodigoELimitaNoNivel6()
    {
        var resultado = ManualCompleto.RebaixarTitulos("## A\n```\n# comentario\n```\n##### B", 3);

        resultado.Should().Be("##### A\n```\n# comentario\n```\n###### B");
    }

    [Fact]
    public async Task Initialize_DeveTrazerDiretivaDoManualCompletoECapacidadeDeRecursos()
    {
        using var client = factory.CreateClient();

        var corpo = await PostAsync(client, """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{}}""");

        var resultado = corpo["result"]!;
        var instrucoes = resultado["instructions"]!.GetValue<string>();
        instrucoes.Should().Contain(ManualCompleto.Uri).And.Contain(ManualCompleto.Nome).And.Contain("ANTES DE QUALQUER OPERAÇÃO")
            .And.Contain("confirmacao").And.Contain("carregar_contexto");
        instrucoes.Length.Should().BeLessThan(4_000, "instruções longas são truncadas por clientes MCP; o manual vai no recurso");
        resultado["capabilities"]!["resources"].Should().NotBeNull();
    }

    [Fact]
    public async Task ResourcesListERead_DevemEntregarOManualCompleto()
    {
        using var client = factory.CreateClient();

        var lista = await PostAsync(client, """{"jsonrpc":"2.0","id":1,"method":"resources/list","params":{}}""");
        var leitura = await PostAsync(client, $$$"""{"jsonrpc":"2.0","id":2,"method":"resources/read","params":{"uri":"{{{ManualCompleto.Uri}}}"}}""");
        var modelos = await PostAsync(client, """{"jsonrpc":"2.0","id":3,"method":"resources/templates/list","params":{}}""");

        var recurso = lista["result"]!["resources"]!.AsArray().Single()!;
        recurso["uri"]!.GetValue<string>().Should().Be(ManualCompleto.Uri);
        recurso["mimeType"]!.GetValue<string>().Should().Be("text/markdown");
        var conteudo = leitura["result"]!["contents"]!.AsArray().Single()!;
        conteudo["text"]!.GetValue<string>().Should().Be(ManualCompleto.Texto);
        modelos["result"]!["resourceTemplates"]!.AsArray().Should().BeEmpty();
    }

    [Fact]
    public async Task ResourcesRead_UriInvalidaOuAusente_DeveDevolverErro()
    {
        using var client = factory.CreateClient();

        var inexistente = await PostAsync(client, """{"jsonrpc":"2.0","id":1,"method":"resources/read","params":{"uri":"manual://outro"}}""");
        var semUri = await PostAsync(client, """{"jsonrpc":"2.0","id":2,"method":"resources/read","params":{}}""");

        inexistente["error"]!["code"]!.GetValue<int>().Should().Be(McpServidor.CodigoRecursoNaoEncontrado);
        semUri["error"]!["code"]!.GetValue<int>().Should().Be(McpCodigosErro.ParametrosInvalidos);
    }

    [Fact]
    public async Task ConsultarManual_ManualCompleto_DeveDevolverAsPartesEmSequencia()
    {
        using var client = factory.CreateClient();
        var total = ManualCompleto.Partes(ConsultarManualTool.TamanhoParteManualCompleto).Count;

        var primeira = await ChamarAsync(client, new JsonObject { ["ferramenta"] = ManualCompleto.Nome });
        var ultima = await ChamarAsync(client, new JsonObject { ["ferramenta"] = "completo", ["parte"] = total });
        var invalida = await ChamarAsync(client, new JsonObject { ["ferramenta"] = ManualCompleto.Nome, ["parte"] = total + 1 });

        primeira["parte"]!.GetValue<int>().Should().Be(1);
        primeira["totalPartes"]!.GetValue<int>().Should().Be(total);
        primeira["proximaParte"]!.GetValue<int>().Should().Be(2);
        primeira["conteudo"]!.GetValue<string>().Should().StartWith("# Manual completo");
        ultima["proximaParte"].Should().BeNull();
        ultima["proximoPasso"]!.GetValue<string>().Should().Be("Fim do manual completo.");
        invalida["sucesso"]!.GetValue<bool>().Should().BeFalse();
        invalida["campo"]!.GetValue<string>().Should().Be("parte");
    }

    private static async Task<JsonNode> PostAsync(HttpClient client, string corpo)
    {
        var resposta = await client.PostAsync(Rota, new StringContent(corpo, Encoding.UTF8, "application/json"));
        return JsonNode.Parse(await resposta.Content.ReadAsStringAsync())!;
    }

    private static async Task<JsonNode> ChamarAsync(HttpClient client, JsonObject argumentos)
    {
        var corpo = new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = 1,
            ["method"] = "tools/call",
            ["params"] = new JsonObject { ["name"] = "consultar_manual", ["arguments"] = argumentos }
        };
        var resposta = await PostAsync(client, corpo.ToJsonString());
        return JsonNode.Parse(resposta["result"]!["content"]![0]!["text"]!.GetValue<string>())!;
    }
}
