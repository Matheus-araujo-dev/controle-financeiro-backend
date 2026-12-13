using System.Net.Http.Json;
using ControleFinanceiro.Api.Tests.Infrastructure;
using FluentAssertions;

namespace ControleFinanceiro.Api.Tests.Cadastros;

/// <summary>
/// Testa filtros e ordenações de ContaGerencialAppService.ListarAsync via endpoint HTTP.
/// </summary>
public sealed class ContasGerenciaisListarTests(CustomWebApplicationFactory factory)
    : IClassFixture<CustomWebApplicationFactory>
{
    private readonly CustomWebApplicationFactory _factory = factory;

    private sealed record ContaGerencialResumo(
        Guid Id,
        string? Codigo,
        string Descricao,
        string Tipo,
        Guid? ContaPaiId,
        string? ContaPaiDescricao,
        bool Ativo,
        bool AceitaLancamentos,
        bool EhPadraoRecebimentoFaturaCartao);

    private sealed record PagedResponse<T>(T[] Items, int TotalItems, int Page, int PageSize, int TotalPages);

    private static Task<System.Net.Http.HttpResponseMessage> CriarAsync(
        System.Net.Http.HttpClient client,
        string codigo,
        string descricao,
        string tipo,
        Guid? contaPaiId = null,
        bool ativo = true) =>
        client.PostAsJsonAsync("/api/v1/contas-gerenciais", new
        {
            codigo,
            descricao,
            tipo,
            contaPaiId,
            ativo,
            ehPadraoRecebimentoFaturaCartao = false
        });

    [Fact]
    public async Task ListarAsync_FiltroSearch_SemCorrespondencia_RetornaVazio()
    {
        await _factory.ResetDatabaseAsync();
        using var client = _factory.CreateClient();

        await CriarAsync(client, "DESP", "Despesas Operacionais", "Despesa");

        // Busca por texto que não existe — exerce o branch do filtro search sem depender do LIKE
        var result = await client.GetFromJsonAsync<PagedResponse<ContaGerencialResumo>>(
            "/api/v1/contas-gerenciais?search=ZZZInexistente&page=1&pageSize=50");

        result!.Items.Should().BeEmpty();
    }

    [Fact]
    public async Task ListarAsync_FiltroTipo_RetornaApenasDespesas()
    {
        await _factory.ResetDatabaseAsync();
        using var client = _factory.CreateClient();

        await CriarAsync(client, "DESP2", "Despesa Filtro", "Despesa");
        await CriarAsync(client, "REC2", "Receita Filtro", "Receita");

        var result = await client.GetFromJsonAsync<PagedResponse<ContaGerencialResumo>>(
            "/api/v1/contas-gerenciais?tipo=Despesa&page=1&pageSize=50");

        result!.Items.Should().NotBeEmpty();
        result.Items.Should().OnlyContain(x => x.Tipo == "Despesa");
    }

    [Fact]
    public async Task ListarAsync_FiltroTipos_MultiSelect_RetornaApenasTiposCombinando()
    {
        await _factory.ResetDatabaseAsync();
        using var client = _factory.CreateClient();

        await CriarAsync(client, "DESP3", "Despesa Multi", "Despesa");
        await CriarAsync(client, "REC3", "Receita Multi", "Receita");

        var result = await client.GetFromJsonAsync<PagedResponse<ContaGerencialResumo>>(
            "/api/v1/contas-gerenciais?tipos=Despesa&tipos=Receita&page=1&pageSize=50");

        result!.Items.Select(x => x.Codigo).Should().Contain(["DESP3", "REC3"]);
        result.Items.Should().OnlyContain(x => x.Tipo == "Despesa" || x.Tipo == "Receita");
    }

    [Fact]
    public async Task ListarAsync_FiltroAtivo_RetornaApenasAtivos()
    {
        await _factory.ResetDatabaseAsync();
        using var client = _factory.CreateClient();

        await CriarAsync(client, "ATIV", "Conta Ativa", "Despesa", null, true);
        await CriarAsync(client, "INAT", "Conta Inativa", "Despesa", null, false);

        var result = await client.GetFromJsonAsync<PagedResponse<ContaGerencialResumo>>(
            "/api/v1/contas-gerenciais?ativo=true&page=1&pageSize=50");

        result!.Items.Should().NotBeEmpty();
        result.Items.Should().OnlyContain(x => x.Ativo);
    }

    [Fact]
    public async Task ListarAsync_FiltroContaPaiId_RetornaApenasFilhas()
    {
        await _factory.ResetDatabaseAsync();
        using var client = _factory.CreateClient();

        var paiResp = await CriarAsync(client, "PAI", "Conta Pai", "Despesa");
        var pai = await paiResp.Content.ReadFromJsonAsync<ContaGerencialResumo>();

        await CriarAsync(client, "FILHA1", "Filha Um", "Despesa", pai!.Id);
        await CriarAsync(client, "RAIZ", "Outra Raiz", "Receita");

        var result = await client.GetFromJsonAsync<PagedResponse<ContaGerencialResumo>>(
            $"/api/v1/contas-gerenciais?contaPaiId={pai.Id}&page=1&pageSize=50");

        result!.Items.Should().NotBeEmpty();
        result.Items.Should().OnlyContain(x => x.ContaPaiId == pai.Id);
    }

    [Fact]
    public async Task ListarAsync_FiltroContaPaiTexto_RetornaApenasFilhas()
    {
        await _factory.ResetDatabaseAsync();
        using var client = _factory.CreateClient();

        var paiResp = await CriarAsync(client, "PAITXT", "Conta Pai Texto", "Despesa");
        var pai = await paiResp.Content.ReadFromJsonAsync<ContaGerencialResumo>();
        await CriarAsync(client, "FILHATXT", "Filha Texto", "Despesa", pai!.Id);

        var result = await client.GetFromJsonAsync<PagedResponse<ContaGerencialResumo>>(
            "/api/v1/contas-gerenciais?contaPai=Pai+Texto&page=1&pageSize=50");

        result!.Items.Should().NotBeEmpty();
        result.Items.Should().OnlyContain(x => x.ContaPaiId == pai.Id);
    }

    [Fact]
    public async Task ListarAsync_FiltroEhPadraoRecebimentoFaturaCartao_RetornaApenasNaoMarcados()
    {
        await _factory.ResetDatabaseAsync();
        using var client = _factory.CreateClient();

        await CriarAsync(client, "NORMAL", "Conta Normal", "Despesa");

        var result = await client.GetFromJsonAsync<PagedResponse<ContaGerencialResumo>>(
            "/api/v1/contas-gerenciais?ehPadraoRecebimentoFaturaCartao=false&page=1&pageSize=50");

        result!.Items.Should().Contain(x => x.Codigo == "NORMAL");
        result.Items.Should().OnlyContain(x => !x.EhPadraoRecebimentoFaturaCartao);
    }

    /// <summary>
    /// Ordenação verificada sem depender da collation do banco: na ordem crescente, cada valor da chave
    /// ocupa um bloco contíguo, e a ordem decrescente traz os mesmos blocos invertidos.
    /// </summary>
    [Theory]
    [InlineData("codigo")]
    [InlineData("descricao")]
    [InlineData("tipo")]
    [InlineData("contapaidescricao")]
    [InlineData("aceitalancamentos")]
    [InlineData("ativo")]
    public async Task ListarAsync_Ordenacao_AscEDescInvertemOsBlocosDaChave(string sortBy)
    {
        await _factory.ResetDatabaseAsync();
        using var client = _factory.CreateClient();

        var pai = await (await CriarAsync(client, "PAIORD", "Pai Ord", "Despesa")).Content.ReadFromJsonAsync<ContaGerencialResumo>();
        var outroPai = await (await CriarAsync(client, "ZPAIORD", "Zeta Pai Ord", "Receita")).Content.ReadFromJsonAsync<ContaGerencialResumo>();
        await CriarAsync(client, "FILHAORD", "Filha Ord", "Despesa", pai!.Id);
        await CriarAsync(client, "FILHA2ORD", "Outra Filha", "Receita", outroPai!.Id);
        await CriarAsync(client, "AA", "AA Desc", "Receita");
        await CriarAsync(client, "ZZ", "ZZ Desc", "Despesa", null, false);

        var asc = await ListarOrdenadoAsync(client, sortBy, "Asc");
        var desc = await ListarOrdenadoAsync(client, sortBy, "Desc");

        Func<ContaGerencialResumo, string> chave = sortBy switch
        {
            "codigo" => x => x.Codigo ?? "",
            "descricao" => x => x.Descricao,
            "tipo" => x => x.Tipo,
            "contapaidescricao" => x => x.ContaPaiDescricao ?? "",
            "aceitalancamentos" => x => x.AceitaLancamentos.ToString(),
            "ativo" => x => x.Ativo.ToString(),
            _ => throw new ArgumentOutOfRangeException(nameof(sortBy)),
        };

        asc.Should().HaveCount(desc.Count).And.HaveCountGreaterThan(5);
        var blocosAsc = Blocos(asc.Select(chave));
        var blocosDesc = Blocos(desc.Select(chave));
        blocosAsc.Should().OnlyHaveUniqueItems($"a ordenação por {sortBy} agrupa valores iguais");
        blocosAsc.Should().HaveCountGreaterThan(1, "o cenário tem mais de um valor para a chave");
        blocosDesc.Should().Equal(Enumerable.Reverse(blocosAsc), $"Desc por {sortBy} é o inverso de Asc");

        if (sortBy == "codigo")
        {
            var codigos = asc.Select(x => x.Codigo).ToList();
            codigos.IndexOf("AA").Should().BeLessThan(codigos.IndexOf("ZZ"));
        }

        if (sortBy == "ativo")
        {
            desc.First().Ativo.Should().BeTrue();
            asc.First().Ativo.Should().BeFalse();
        }
    }

    private static async Task<List<ContaGerencialResumo>> ListarOrdenadoAsync(HttpClient client, string sortBy, string direcao)
    {
        var result = await client.GetFromJsonAsync<PagedResponse<ContaGerencialResumo>>(
            $"/api/v1/contas-gerenciais?sortBy={sortBy}&sortDirection={direcao}&page=1&pageSize=200");
        result!.TotalItems.Should().Be(result.Items.Length, "a página tem que conter todas as contas");
        return [.. result.Items];
    }

    private static List<string> Blocos(IEnumerable<string> chaves)
    {
        var blocos = new List<string>();
        foreach (var chave in chaves)
        {
            if (blocos.Count == 0 || blocos[^1] != chave)
            {
                blocos.Add(chave);
            }
        }

        return blocos;
    }
}
