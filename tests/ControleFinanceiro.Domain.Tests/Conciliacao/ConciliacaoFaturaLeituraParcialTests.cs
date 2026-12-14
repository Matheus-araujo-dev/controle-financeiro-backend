using ControleFinanceiro.Domain.Conciliacao;
using FluentAssertions;

namespace ControleFinanceiro.Domain.Tests.Conciliacao;

public sealed class ConciliacaoFaturaLeituraParcialTests
{
    private static (Domain.Conciliacao.Conciliacao Sessao, ItemConciliacao Item) Nova()
    {
        var item = ItemConciliacao.CriarFatura(new DateOnly(2026, 4, 5), "LOJA", 50m, "chave", 1, 1);
        return (Domain.Conciliacao.Conciliacao.CriarFatura("fatura.csv", Guid.NewGuid(), "hash", [item], null, 80m, FormatoArquivo.Csv), item);
    }

    [Fact]
    public void LeituraCompleta_NaoExigeAceite()
    {
        var (sessao, _) = Nova();

        sessao.LeituraParcial.Should().BeFalse();
        sessao.Formato.Should().Be(FormatoArquivo.Csv);
        sessao.Invoking(x => x.ExigirLeituraAceita()).Should().NotThrow();
        sessao.AceitarLeituraParcial(DateTime.UtcNow);
        sessao.LeituraParcialAceitaEmUtc.Should().BeNull("não havia o que aceitar");
    }

    [Fact]
    public void LeituraParcial_BloqueiaAteOAceite_EOAceiteNaoMudaDepois()
    {
        var (sessao, _) = Nova();
        sessao.MarcarLeituraParcial(30.004m);

        sessao.LeituraParcial.Should().BeTrue();
        sessao.DiferencaLeitura.Should().Be(30m);
        sessao.Invoking(x => x.ExigirLeituraAceita()).Should().Throw<InvalidOperationException>().WithMessage("*parcial*");

        var primeira = new DateTime(2026, 4, 10, 12, 0, 0, DateTimeKind.Utc);
        sessao.AceitarLeituraParcial(primeira);
        sessao.AceitarLeituraParcial(primeira.AddHours(1));

        sessao.LeituraParcialAceitaEmUtc.Should().Be(primeira);
        sessao.Invoking(x => x.ExigirLeituraAceita()).Should().NotThrow();
    }

    [Fact]
    public void Sugestao_FicaEmCampoProprio_SemTocarNoRascunho()
    {
        var (sessao, item) = Nova();

        sessao.DefinirSugestaoFatura(item.Id, "{\"descricao\":\"Loja\"}");

        item.SugestaoJson.Should().Be("{\"descricao\":\"Loja\"}");
        item.RascunhoJson.Should().BeNull();
        sessao.Invoking(x => x.DefinirSugestaoFatura(Guid.NewGuid(), "{}")).Should().Throw<InvalidOperationException>();
        item.Invoking(x => x.DefinirSugestaoFatura(" ")).Should().Throw<ArgumentException>();
        item.Invoking(x => x.DefinirSugestaoFatura(new string('x', 8193))).Should().Throw<ArgumentException>();

        sessao.IgnorarItem(item.Id);
        item.Invoking(x => x.DefinirSugestaoFatura("{}")).Should().Throw<InvalidOperationException>("item já processado");
    }

    [Fact]
    public void MemoriaEstabelecimento_RenomearChave_ValidaAChave()
    {
        var memoria = MemoriaEstabelecimento.Criar(Guid.NewGuid(), "PAG PADARIA");

        memoria.RenomearChave(" PADARIA ");

        memoria.Chave.Should().Be("PADARIA");
        memoria.Invoking(x => x.RenomearChave(" ")).Should().Throw<ArgumentException>();
        memoria.Invoking(x => x.RenomearChave(new string('x', 501))).Should().Throw<ArgumentException>();
    }
}
