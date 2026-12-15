using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Application.FinanceAI.Agente;
using ControleFinanceiro.Application.FinanceAI.Manual;
using ControleFinanceiro.Application.FinanceAI.Tools;
using ControleFinanceiro.Domain.Identidade;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;

namespace ControleFinanceiro.Api.Tests.FinanceAI;

/// <summary>
/// Manual do MCP: toda ferramenta registrada tem manual escrito, toda receita JSON usa só campos
/// (e valores) do schema real da ferramenta, e o manual é servido pela ferramenta consultar_manual
/// e pela API REST.
/// </summary>
public sealed class ManualMcpTests(CustomWebApplicationFactory factory) : IClassFixture<CustomWebApplicationFactory>
{
    private static readonly string[] SecoesObrigatorias = ["para_que_serve", "quando_usar"];

    private List<IFinanceTool> Ferramentas(IServiceProvider services) => services.GetServices<IFinanceTool>().ToList();

    [Fact]
    public void TodaFerramentaRegistrada_DeveTerManualEscrito()
    {
        using var scope = factory.Services.CreateScope();
        var nomes = Ferramentas(scope.ServiceProvider).Select(f => f.Name).ToList();

        nomes.Where(n => !ManualMcp.PossuiManual(n)).Should().BeEmpty(
            "toda ferramenta do MCP precisa de um arquivo FinanceAI/Manual/Conteudo/<ferramenta>.md");
        ConteudoManual.Nomes.Where(n => n != ConteudoManual.VisaoGeral && !nomes.Contains(n)).Should().BeEmpty(
            "manual sem ferramenta registrada indica ferramenta renomeada ou removida");
    }

    [Fact]
    public void TodoManual_DeveTerAsSecoesBasicasEFerramentaDeEscritaDeveTerReceitas()
    {
        using var scope = factory.Services.CreateScope();
        foreach (var ferramenta in Ferramentas(scope.ServiceProvider))
        {
            var documento = ConteudoManual.Obter(ferramenta.Name)!;
            documento.Resumo.Should().NotBeNullOrWhiteSpace(ferramenta.Name);
            GruposManual.Todos.Select(g => g.Chave).Should().Contain(documento.Grupo, ferramenta.Name);
            documento.Secoes.Select(s => s.Chave).Should().Contain(SecoesObrigatorias, ferramenta.Name);
            if (!FerramentasSomenteLeitura.Contem(ferramenta.Name))
                documento.Receitas.Should().NotBeEmpty($"{ferramenta.Name} grava e precisa de receitas JSON");
        }
    }

    [Fact]
    public void Receitas_DevemUsarSomenteCamposEValoresDoSchemaDaFerramenta()
    {
        using var scope = factory.Services.CreateScope();
        var ferramentas = Ferramentas(scope.ServiceProvider).ToDictionary(f => f.Name);
        var problemas = new List<string>();

        foreach (var nome in ConteudoManual.Nomes)
        {
            foreach (var receita in ConteudoManual.Obter(nome)!.Receitas)
            {
                var origem = $"{nome}.md / '{receita.Titulo}'";
                if (!ferramentas.TryGetValue(receita.Ferramenta, out var ferramenta))
                {
                    problemas.Add($"{origem}: ferramenta '{receita.Ferramenta}' não existe");
                    continue;
                }

                JsonObject argumentos;
                try
                {
                    argumentos = JsonNode.Parse(receita.Json)!.AsObject();
                }
                catch (Exception ex) when (ex is JsonException or InvalidOperationException)
                {
                    problemas.Add($"{origem}: JSON inválido ({ex.Message})");
                    continue;
                }

                var esquema = JsonNode.Parse(ConfirmacaoEscrita.Schema(ferramenta))!.AsObject();
                Conferir(esquema, argumentos, origem, problemas);
            }
        }

        problemas.Should().BeEmpty();
    }

    /// <summary>Campos desconhecidos (em qualquer nível) e valores fora do enum do schema.</summary>
    private static void Conferir(JsonObject esquema, JsonNode? valor, string caminho, List<string> problemas)
    {
        if (esquema["enum"] is JsonArray valores && valor is JsonValue v && v.TryGetValue<string>(out var texto)
            && !valores.Any(e => e?.ToString() == texto))
            problemas.Add($"{caminho}: valor '{texto}' fora de [{string.Join(", ", valores)}]");

        switch (valor)
        {
            case JsonObject objeto when esquema["properties"] is JsonObject propriedades:
                foreach (var (campo, filho) in objeto)
                {
                    if (propriedades[campo] is JsonObject definicao)
                        Conferir(definicao, filho, $"{caminho}.{campo}", problemas);
                    else
                        problemas.Add($"{caminho}: campo '{campo}' não existe no schema");
                }
                break;
            case JsonArray lista when esquema["items"] is JsonObject itens:
                foreach (var item in lista)
                    Conferir(itens, item, $"{caminho}[]", problemas);
                break;
        }
    }

    [Fact]
    public void CamposGerados_DevemVirDoSchemaDaOperacao()
    {
        using var scope = factory.Services.CreateScope();
        var criar = Ferramentas(scope.ServiceProvider).Single(f => f.Name == "criar_lancamento");

        var manual = ManualMcp.Montar(criar);

        var nomes = manual.Campos.Select(c => c.Nome).ToList();
        nomes.Should().Contain(["descricao", "valor", "divisaoEntrePagadores", "modoDivisao", "recorrente", "confirmacao", "itens", "atomico"]);
        manual.Campos.Single(c => c.Nome == "descricao").Obrigatorio.Should().BeTrue();
        manual.Campos.Single(c => c.Nome == "modoDivisao").Valores.Should().Equal("unica", "cada");
        manual.Campos.Single(c => c.Nome == "divisaoEntrePagadores").Itens!.Select(i => i.Nome).Should().Equal("pagador", "valor", "percentual");
        manual.Campos.Single(c => c.Nome == "parcelas").Padrao.Should().Be("1");
        manual.Secoes.Select(s => s.Chave).Should().ContainInOrder("para_que_serve", "quando_usar", ManualMcp.ChaveCampos, "divisao", "receitas");
        manual.Secoes.Single(s => s.Chave == ManualMcp.ChaveCampos).Markdown.Should().Contain("| `divisaoEntrePagadores[].percentual` |");
        manual.AceitaLote.Should().BeTrue();
        manual.SomenteLeitura.Should().BeFalse();
    }

    [Fact]
    public void Indice_DeveAgruparTodasAsFerramentas()
    {
        using var scope = factory.Services.CreateScope();
        var ferramentas = Ferramentas(scope.ServiceProvider);

        var indice = ManualMcp.Indice(ferramentas);

        indice.Grupos.SelectMany(g => g.Ferramentas).Should().HaveCount(ferramentas.Count);
        indice.Grupos.Select(g => g.Chave).Should().NotContain(GruposManual.Outros);
        indice.VisaoGeral.Select(s => s.Chave).Should().Contain(["pessoas", "fatura", "recorrencia", "divisao", "confirmacao", "lote", "lixeira", "desfazer"]);
        ManualMcp.Markdown(indice).Should().Contain("consultar_manual [leitura]").And.Contain("criar_lancamento [escrita] [lote]");
    }

    [Fact]
    public void Interpretar_DeveLerMetadadosSecoesEReceitas()
    {
        var documento = ConteudoManual.Interpretar("x", """
            ---
            grupo: consulta
            resumo: Algo
            ---
            ## Título Ação {#acao}
            texto
            ### Receita A
            ```json
            { "a": 1 }
            ```
            ## Sem Chave Explícita
            ```json outra
            {}
            ```
            ```bash
            echo
            ```
            """.Replace("            ", string.Empty, StringComparison.Ordinal));

        documento.Grupo.Should().Be("consulta");
        documento.Resumo.Should().Be("Algo");
        documento.Secoes.Select(s => s.Chave).Should().Equal("acao", "sem_chave_explicita");
        documento.Receitas.Should().HaveCount(2);
        documento.Receitas[0].Should().Be(new ReceitaManual("Receita A", "x", "{ \"a\": 1 }"));
        documento.Receitas[1].Ferramenta.Should().Be("outra");
        ConteudoManual.Interpretar("y", "## Só").Grupo.Should().Be(GruposManual.Outros);
        GruposManual.Titulo("inexistente").Should().Be("inexistente");
    }

    [Fact]
    public void Montar_FerramentaSemManual_DeveGerarComDescricaoECampos()
    {
        var manual = ManualMcp.Montar(new FerramentaFalsa("{\"properties\":{\"x\":{\"type\":\"array\",\"items\":{\"type\":\"string\",\"enum\":[\"a\"]}}}}"));

        manual.Grupo.Should().Be(GruposManual.Outros);
        manual.Resumo.Should().Be("Faz algo.");
        manual.Secoes.Select(s => s.Chave).Should().Equal("para_que_serve", ManualMcp.ChaveCampos);
        manual.Campos.Single(c => c.Nome == "x").Tipo.Should().Be("array<string>");
        manual.Campos.Single(c => c.Nome == "x").Valores.Should().Equal("a");
        ManualMcp.Campos(new FerramentaFalsa("{inválido")).Should().ContainSingle(c => c.Nome == "confirmacao");
        ManualMcp.TabelaCampos([]).Should().Contain("não recebe campos");
    }

    private sealed class FerramentaFalsa(string schema) : IFinanceTool
    {
        public string Name => "ferramenta_falsa_sem_manual";
        public string Description => "Faz algo. E mais.";
        public string InputSchema => schema;
        public Task<string> ExecuteAsync(string inputJson, ToolContext context, CancellationToken cancellationToken) => Task.FromResult("{}");
    }

    private static ToolContext Contexto() => new(Guid.NewGuid(), Guid.NewGuid(), PapelFamilia.Visualizador, "Família");

    private async Task<JsonObject> ConsultarAsync(object argumentos)
    {
        using var scope = factory.Services.CreateScope();
        var tool = Ferramentas(scope.ServiceProvider).Single(f => f.Name == "consultar_manual");
        var saida = await tool.ExecuteAsync(JsonSerializer.Serialize(argumentos), Contexto(), CancellationToken.None);
        saida.Length.Should().BeLessThanOrEqualTo(ExecutorFerramentas.MaximoCaracteresSaida);
        return JsonNode.Parse(saida)!.AsObject();
    }

    [Fact]
    public async Task ConsultarManual_TodaSecaoDeTodaFerramenta_DeveCaberNumaResposta()
    {
        using var scope = factory.Services.CreateScope();
        var nomes = Ferramentas(scope.ServiceProvider).Select(f => f.Name).Append(ConteudoManual.VisaoGeral).ToList();
        foreach (var nome in nomes)
        {
            var inteiro = await ConsultarAsync(new { ferramenta = nome });
            foreach (var secao in inteiro["secoes"]!.AsArray().Select(s => s!.GetValue<string>()))
            {
                var trecho = await ConsultarAsync(new { ferramenta = nome, secao });
                trecho["conteudo"]!.GetValue<string>().Should().NotContain("(seção cortada)", $"{nome}/{secao}");
            }
        }
    }

    [Fact]
    public async Task ConsultarManual_SemArgumentos_DeveDevolverIndice()
    {
        var resposta = await ConsultarAsync(new { });

        resposta["manual"]!.GetValue<string>().Should().Be("indice");
        resposta["conteudo"]!.GetValue<string>().Should().Contain("criar_lancamento").And.Contain("visao_geral");
    }

    [Fact]
    public async Task ConsultarManual_FerramentaGrande_DeveCaberEListarSecoesRestantes()
    {
        var resposta = await ConsultarAsync(new { ferramenta = "criar_lancamento" });

        resposta["manual"]!.GetValue<string>().Should().Be("criar_lancamento");
        resposta["tipo"]!.GetValue<string>().Should().Be("escrita");
        resposta["secoes"]!.AsArray().Select(s => s!.GetValue<string>()).Should().Contain(["campos", "divisao", "receitas"]);
        if (resposta["secoesNaoIncluidas"] is JsonArray omitidas)
            resposta["proximoPasso"]!.GetValue<string>().Should().Contain(omitidas[0]!.GetValue<string>());
    }

    [Fact]
    public async Task ConsultarManual_Secao_DeveDevolverSoOTrecho()
    {
        var resposta = await ConsultarAsync(new { ferramenta = "CRIAR_LANCAMENTO", secao = "divisao" });

        resposta["secao"]!.GetValue<string>().Should().Be("divisao");
        resposta["conteudo"]!.GetValue<string>().Should().Contain("\"unica\"").And.Contain("\"cada\"").And.NotContain("## Receitas");
    }

    [Fact]
    public async Task ConsultarManual_VisaoGeral_DeveTrazerConceitos()
    {
        var inteira = await ConsultarAsync(new { ferramenta = "visao_geral" });
        var secao = await ConsultarAsync(new { ferramenta = "visao_geral", secao = "divisao" });

        inteira["secoes"]!.AsArray().Should().NotBeEmpty();
        secao["conteudo"]!.GetValue<string>().Should().Contain("Recorrência");
    }

    [Fact]
    public async Task ConsultarManual_NomesInvalidos_DevemDevolverErroComOpcoes()
    {
        var ferramenta = await ConsultarAsync(new { ferramenta = "lancamento" });
        var secao = await ConsultarAsync(new { ferramenta = "criar_lancamento", secao = "nao_existe" });

        ferramenta["sucesso"]!.GetValue<bool>().Should().BeFalse();
        ferramenta["opcoes"]!.AsArray().Select(o => o!["valor"]!.GetValue<string>()).Should().Contain(["visao_geral", "criar_lancamento"]);
        secao["campo"]!.GetValue<string>().Should().Be("secao");
        secao["opcoes"]!.AsArray().Should().NotBeEmpty();
    }

    [Fact]
    public async Task ConsultarManual_DeveSerLeituraEEstarNasInstrucoesDoServidor()
    {
        FerramentasSomenteLeitura.Contem("consultar_manual").Should().BeTrue();
        using var client = factory.CreateClient();
        var resposta = await client.PostAsync("/api/v1/mcp", new StringContent(
            """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{}}""", System.Text.Encoding.UTF8, "application/json"));

        var corpo = JsonNode.Parse(await resposta.Content.ReadAsStringAsync())!;
        corpo["result"]!["instructions"]!.GetValue<string>().Should().Contain("consultar_manual").And.Contain("visao_geral");
    }

    [Fact]
    public async Task Rest_Indice_DeveListarGruposSemFerramentasSoDoChat()
    {
        using var client = factory.CreateClient();

        var indice = await client.GetFromJsonAsync<IndiceManual>("/api/v1/mcp/manual");

        var nomes = indice!.Grupos.SelectMany(g => g.Ferramentas).Select(f => f.Ferramenta).ToList();
        nomes.Should().Contain("consultar_manual").And.NotContain("ler_documento_anexo");
        indice.Instrucoes.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task Rest_Ferramenta_DeveDevolverManualComCamposEReceitas()
    {
        using var client = factory.CreateClient();

        var manual = await client.GetFromJsonAsync<ManualFerramenta>("/api/v1/mcp/manual/criar_lancamento");
        var visao = await client.GetFromJsonAsync<ManualFerramenta>("/api/v1/mcp/manual/visao_geral");
        var inexistente = await client.GetAsync("/api/v1/mcp/manual/nao_existe");
        var soChat = await client.GetAsync("/api/v1/mcp/manual/ler_documento_anexo");

        manual!.Campos.Should().Contain(c => c.Nome == "modoDivisao");
        manual.Receitas.Should().NotBeEmpty();
        visao!.Secoes.Should().Contain(s => s.Chave == "divisao");
        inexistente.StatusCode.Should().Be(HttpStatusCode.NotFound);
        soChat.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Rest_SemCredencial_DeveRetornar401()
    {
        using var client = factory.CreateAnonymousClient();

        (await client.GetAsync("/api/v1/mcp/manual")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }
}
