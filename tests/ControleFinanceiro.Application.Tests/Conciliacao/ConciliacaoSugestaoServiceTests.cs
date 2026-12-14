using ControleFinanceiro.Application.Conciliacao;
using ControleFinanceiro.Contracts.Conciliacao;
using ControleFinanceiro.Domain.Conciliacao;
using FluentAssertions;

namespace ControleFinanceiro.Application.Tests.Conciliacao;

/// <summary>
/// Sugestão da LLM na importação: descrição limpa, baixa confiança sinalizada, sugestão de criação
/// de categoria/recebedor sem cadastro adequado e memória como fallback se a LLM falhar.
/// </summary>
public sealed class ConciliacaoSugestaoServiceTests
{
    private static ItemConciliacao Item(string descricao) =>
        ItemConciliacao.CriarFatura(new DateOnly(2026, 4, 5), descricao, 35.90m, "chave-" + descricao, 1, 1);

    [Fact]
    public void Parse_BaixaConfianca_E_SugestoesDeCriacao_SemVinculo()
    {
        var item = Item("PAG*GENERICO 123");
        var json = $$"""{"sugestoes":[{"itemId":"{{item.Id}}","descricao":"Compra genérica","recebedorId":null,"pagadorId":null,"contaGerencialId":null,"confianca":0.2,"baixaConfianca":true,"motivoBaixaConfianca":"Nome cortado e genérico","categoriaSugeridaNova":"Compras diversas","recebedorSugeridoNovo":"Loja Genérica"}]}""";

        var sugestao = ConciliacaoSugestaoService.ParseSugestoes(json, [item], new HashSet<Guid>(), new HashSet<Guid>(), new HashSet<Guid>())
            .Sugestoes.Single();

        sugestao.Descricao.Should().Be("Compra genérica");
        sugestao.BaixaConfianca.Should().BeTrue();
        sugestao.MotivoBaixaConfianca.Should().Contain("genérico");
        sugestao.CategoriaSugeridaNova.Should().Be("Compras diversas");
        sugestao.RecebedorSugeridoNovo.Should().Be("Loja Genérica");
    }

    [Fact]
    public void Parse_ComVinculo_DescartaSugestaoDeCriacao()
    {
        var item = Item("CLIN VET AMIGO BICHO");
        var categoriaId = Guid.NewGuid();
        var recebedorId = Guid.NewGuid();
        var json = $$"""{"sugestoes":[{"itemId":"{{item.Id}}","descricao":"Clínica Veterinária Amigo Bicho","recebedorId":"{{recebedorId}}","pagadorId":null,"contaGerencialId":"{{categoriaId}}","confianca":0.9,"baixaConfianca":false,"categoriaSugeridaNova":"Pet","recebedorSugeridoNovo":"Amigo Bicho"}]}""";

        var sugestao = ConciliacaoSugestaoService.ParseSugestoes(json, [item],
                new HashSet<Guid> { categoriaId }, new HashSet<Guid> { recebedorId }, new HashSet<Guid>())
            .Sugestoes.Single();

        sugestao.Descricao.Should().Be("Clínica Veterinária Amigo Bicho");
        sugestao.BaixaConfianca.Should().BeFalse();
        sugestao.CategoriaSugeridaNova.Should().BeNull();
        sugestao.RecebedorSugeridoNovo.Should().BeNull();
    }

    [Fact]
    public void Fallback_SemLlm_MemoriaContinuaValendo()
    {
        var item = Item("ACADEMIA FORMA");
        var categoriaId = Guid.NewGuid();
        var recebedorId = Guid.NewGuid();
        var pagadorId = Guid.NewGuid();
        var preferencias = new Dictionary<string, PreferenciasFaturaResponse>
        {
            [EstabelecimentoKey.Normalizar(item.Descricao)] = new(
                "Academia Forma", pagadorId, recebedorId,
                [new RateioMemoriaResponse(categoriaId, 1m)], null, null, null,
                Origem: OrigemSugestaoFatura.Memoria, Confianca: 1)
        };

        var sugestao = ConciliacaoSugestaoService.FallbackComMemoria(
                [item], new Dictionary<Guid, (Guid?, double)>(), preferencias)
            .Sugestoes.Single();

        sugestao.Descricao.Should().Be("Academia Forma");
        sugestao.RecebedorId.Should().Be(recebedorId);
        sugestao.PagadorId.Should().Be(pagadorId);
        sugestao.ContaGerencialId.Should().Be(categoriaId);
        sugestao.Origem.Should().Be(OrigemSugestaoFatura.Memoria);
    }

    [Fact]
    public void Parse_TiposInesperados_NaoDerrubamAsSugestoes()
    {
        var item = Item("PAG*GENERICO 123");
        var json = $$"""{"sugestoes":[{"itemId":"{{item.Id}}","descricao":"Compra genérica","recebedorId":null,"pagadorId":null,"contaGerencialId":null,"confianca":0.2,"baixaConfianca":"sim","motivoBaixaConfianca":42,"categoriaSugeridaNova":"  Compras diversas  ","recebedorSugeridoNovo":""}]}""";

        var sugestao = ConciliacaoSugestaoService.ParseSugestoes(json, [item], new HashSet<Guid>(), new HashSet<Guid>(), new HashSet<Guid>())
            .Sugestoes.Single();

        sugestao.BaixaConfianca.Should().BeTrue("confiança abaixo de 0.5 já sinaliza baixa confiança");
        sugestao.MotivoBaixaConfianca.Should().BeNull();
        sugestao.CategoriaSugeridaNova.Should().Be("Compras diversas");
        sugestao.RecebedorSugeridoNovo.Should().BeNull();
    }

    [Fact]
    public void Parse_BaixaConfiancaExplicita_ComConfiancaAlta_MantemMotivo()
    {
        var item = Item("LOJA AMBIGUA");
        var json = $$"""{"sugestoes":[{"itemId":"{{item.Id}}","descricao":"Loja Ambígua","recebedorId":null,"pagadorId":null,"contaGerencialId":null,"confianca":0.9,"baixaConfianca":true,"motivoBaixaConfianca":"Nome ambíguo"}]}""";

        var sugestao = ConciliacaoSugestaoService.ParseSugestoes(json, [item], new HashSet<Guid>(), new HashSet<Guid>(), new HashSet<Guid>())
            .Sugestoes.Single();

        sugestao.BaixaConfianca.Should().BeTrue();
        sugestao.MotivoBaixaConfianca.Should().Be("Nome ambíguo");
    }

    [Fact]
    public void Fallback_SemMemoria_UsaHeuristica()
    {
        var item = Item("LOJA DESCONHECIDA");

        var sugestao = ConciliacaoSugestaoService.FallbackComMemoria(
                [item], new Dictionary<Guid, (Guid?, double)>(),
                new Dictionary<string, PreferenciasFaturaResponse>())
            .Sugestoes.Single();

        sugestao.ItemId.Should().Be(item.Id);
        sugestao.ContaGerencialId.Should().BeNull();
    }

    [Fact]
    public void Fallback_MemoriaSemRateios_NaoEscolheCategoria()
    {
        var item = Item("ACADEMIA FORMA");
        var preferencias = new Dictionary<string, PreferenciasFaturaResponse>
        {
            [EstabelecimentoKey.Normalizar(item.Descricao)] = new(
                null, null, null, null, null, null, null)
        };

        var sugestao = ConciliacaoSugestaoService.FallbackComMemoria(
                [item], new Dictionary<Guid, (Guid?, double)>(), preferencias)
            .Sugestoes.Single();

        sugestao.ContaGerencialId.Should().BeNull();
        sugestao.Confianca.Should().Be(0);
        sugestao.Origem.Should().Be(OrigemSugestaoFatura.Memoria);
    }

    [Fact]
    public void Prompt_PedeDescricaoLimpa_BaixaConfianca_E_SugestaoDeCriacao()
    {
        var prompt = ConciliacaoSugestaoService.MontarPrompt("categorias", "recebedores", "responsaveis", "{}");

        prompt.Should().Contain("Clínica Veterinária Amigo Bicho")
            .And.Contain("baixaConfianca")
            .And.Contain("categoriaSugeridaNova")
            .And.Contain("recebedorSugeridoNovo")
            .And.Contain("memoria");
    }
}
