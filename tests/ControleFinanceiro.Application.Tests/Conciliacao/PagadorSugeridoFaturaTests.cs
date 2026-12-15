using ControleFinanceiro.Application.Conciliacao;
using ControleFinanceiro.Contracts.Conciliacao;
using FluentAssertions;

namespace ControleFinanceiro.Application.Tests.Conciliacao;

public sealed class PagadorSugeridoFaturaTests
{
    private static readonly Guid ContaA = Guid.NewGuid(), ContaB = Guid.NewGuid(), ContaSemMembro = Guid.NewGuid();
    private static readonly Guid Ana = Guid.NewGuid(), Beto = Guid.NewGuid();

    [Fact]
    public void MembroComum_UmaConta_UsaOMembroDela()
    {
        var membros = new Dictionary<Guid, Guid> { [ContaA] = Ana };
        PagadorSugeridoFatura.MembroComum([ContaA], membros).Should().Be(Ana);
        PagadorSugeridoFatura.MembroComum([ContaSemMembro], membros).Should().BeNull();
        PagadorSugeridoFatura.MembroComum([], membros).Should().BeNull();
    }

    [Fact]
    public void MembroComum_Rateio_SoQuandoTodasAsPartesTemOMesmoMembro()
    {
        PagadorSugeridoFatura.MembroComum([ContaA, ContaB], new Dictionary<Guid, Guid> { [ContaA] = Ana, [ContaB] = Ana }).Should().Be(Ana);
        PagadorSugeridoFatura.MembroComum([ContaA, ContaB], new Dictionary<Guid, Guid> { [ContaA] = Ana, [ContaB] = Beto }).Should().BeNull();
        PagadorSugeridoFatura.MembroComum([ContaA, ContaSemMembro], new Dictionary<Guid, Guid> { [ContaA] = Ana }).Should().BeNull();
    }

    [Fact]
    public void Resolver_SegueAOrdem_MemoriaMembroSugestaoPadrao()
    {
        var memoria = Guid.NewGuid();
        var sugerido = Guid.NewGuid();
        var padrao = Guid.NewGuid();
        PagadorSugeridoFatura.Resolver(memoria, Ana, sugerido, padrao).Should().Be(((Guid?)memoria, PagadorSugeridoFatura.Origem.Memoria));
        PagadorSugeridoFatura.Resolver(null, Ana, sugerido, padrao).Should().Be(((Guid?)Ana, PagadorSugeridoFatura.Origem.ContaGerencial));
        PagadorSugeridoFatura.Resolver(null, null, sugerido, padrao).Should().Be(((Guid?)sugerido, PagadorSugeridoFatura.Origem.Sugestao));
        PagadorSugeridoFatura.Resolver(null, null, null, padrao).Should().Be(((Guid?)padrao, PagadorSugeridoFatura.Origem.Padrao));
        PagadorSugeridoFatura.Resolver(null, null, null, null).Should().Be(((Guid?)null, (string?)null));
    }

    [Fact]
    public void ContasDoItem_UsaORateioDaMemoria_SenaoAContaSugerida()
    {
        var preferencias = new PreferenciasFaturaResponse(null, null, null, [new(ContaA, 0.5m), new(ContaB, 0.5m)], null, null, null);
        var sugestao = new SugestaoItemConciliacaoResponse(Guid.NewGuid(), null, null, null, ContaSemMembro, 0.9);
        PagadorSugeridoFatura.ContasDoItem(preferencias, sugestao).Should().BeEquivalentTo([ContaA, ContaB]);
        PagadorSugeridoFatura.ContasDoItem(null, sugestao).Should().BeEquivalentTo([ContaSemMembro]);
        PagadorSugeridoFatura.ContasDoItem(null, null).Should().BeEmpty();
    }
}
