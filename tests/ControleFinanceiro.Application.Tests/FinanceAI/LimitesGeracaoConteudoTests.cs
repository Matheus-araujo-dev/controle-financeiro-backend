using System.Text.Json.Nodes;
using ControleFinanceiro.Application.FinanceAI;
using ControleFinanceiro.Application.FinanceAI.Tools;
using ControleFinanceiro.Domain.Identidade;
using FluentAssertions;

namespace ControleFinanceiro.Application.Tests.FinanceAI;

/// <summary>SEG-16: argumentos do modelo não podem pedir arquivos gigantes.</summary>
public sealed class LimitesGeracaoConteudoTests
{
    private static readonly ToolContext Contexto = new(Guid.NewGuid(), Guid.NewGuid(), PapelFamilia.Membro, "F");

    [Theory]
    [InlineData(20000, 4000)]
    [InlineData(1, 100)]
    [InlineData(null, 800)]
    public void DimensaoDoGrafico_FicaEntreOsLimites(int? solicitada, int esperada)
    {
        LimitesGeracaoConteudo.DimensaoGrafico(solicitada, 800).Should().Be(esperada);
    }

    [Fact]
    public async Task Geradores_AcimaDoLimite_RecusamSemGerar()
    {
        // O gerador nunca é chamado: a validação vem antes (null aqui quebraria o teste se fosse).
        var pontos = new JsonArray(Enumerable.Range(0, LimitesGeracaoConteudo.MaximoPontosGrafico + 1)
            .Select(i => (JsonNode)new JsonObject { ["rotulo"] = $"p{i}", ["valor"] = i }).ToArray());
        var grafico = await new GerarGraficoTool(null!).ExecuteAsync(
            new JsonObject { ["tipo"] = "barra", ["titulo"] = "x", ["dados"] = pontos }.ToJsonString(), Contexto, CancellationToken.None);
        grafico.Should().Contain("erro");

        var linhas = new JsonArray(Enumerable.Range(0, LimitesGeracaoConteudo.MaximoLinhasPlanilha + 1)
            .Select(_ => (JsonNode)new JsonArray((JsonNode)1)).ToArray());
        var excel = await new GerarExcelTool(null!).ExecuteAsync(
            new JsonObject { ["planilhas"] = new JsonArray(new JsonObject { ["nome"] = "a", ["colunas"] = new JsonArray((JsonNode)"c"), ["linhas"] = linhas }) }
                .ToJsonString(), Contexto, CancellationToken.None);
        excel.Should().Contain("erro");

        var pdf = await new GerarPdfTool(null!).ExecuteAsync(
            new JsonObject { ["titulo"] = "x", ["conteudo"] = new string('a', LimitesGeracaoConteudo.MaximoCaracteresPdf + 1) }.ToJsonString(),
            Contexto, CancellationToken.None);
        pdf.Should().Contain("erro");
    }
}
