using ControleFinanceiro.Application.Conciliacao;
using FluentAssertions;

namespace ControleFinanceiro.Application.Tests.Conciliacao;

/// <summary>LOG-09: CSV de extrato com colunas pelo cabeçalho, aspas e linhas ignoradas contadas.</summary>
public sealed class ExtratoCsvReaderTests
{
    [Fact]
    public void SeparadoPorVirgula_ComAspasEValorPtBr()
    {
        var resultado = ExtratoCsvReader.Ler("Data,Descrição,Valor\n01/06/2026,\"Mercado, loja 1\",\"-1.234,56\"\n");

        resultado.LinhasIgnoradas.Should().Be(0);
        var transacao = resultado.Transacoes.Should().ContainSingle().Subject;
        transacao.Descricao.Should().Be("Mercado, loja 1");
        transacao.Valor.Should().Be(-1234.56m);
        transacao.Data.Should().Be(new DateOnly(2026, 6, 1));
    }

    [Fact]
    public void ColunasEmOutraOrdem_SaoIdentificadasPeloCabecalho()
    {
        var resultado = ExtratoCsvReader.Ler("Valor;Histórico;Nº Documento;Data Lançamento\n-35.90;Padaria;778;2026-06-02");

        var transacao = resultado.Transacoes.Should().ContainSingle().Subject;
        transacao.Valor.Should().Be(-35.90m);
        transacao.Descricao.Should().Be("Padaria");
        transacao.Documento.Should().Be("778");
        transacao.Data.Should().Be(new DateOnly(2026, 6, 2));
    }

    [Fact]
    public void ColunasDeCreditoEDebito_ViramValorComSinal()
    {
        var resultado = ExtratoCsvReader.Ler("Data\tDescrição\tCrédito (R$)\tDébito (R$)\n03/06/2026\tSalário\t5.000,00\t\n04/06/2026\tAluguel\t\t1.500,00");

        resultado.Transacoes.Select(t => t.Valor).Should().Equal(5000m, -1500m);
    }

    [Fact]
    public void LinhasNaoReconhecidas_SaoContadas()
    {
        var resultado = ExtratoCsvReader.Ler("data;descricao;valor;documento\n01/06/2026;Mercado;-10,00;1\n\nSaldo anterior;;;\n32/13/2026;Inválida;-5,00;2\n02/06/2026;Sem valor;abc;3\n");

        resultado.Transacoes.Should().ContainSingle();
        resultado.LinhasIgnoradas.Should().Be(3);
    }

    [Fact]
    public void SemCabecalhoReconhecido_UsaOrdemPadraoEIncluiPrimeiraLinhaSeForTransacao()
    {
        var resultado = ExtratoCsvReader.Ler("01/06/2026;Mercado;-10,00;1\n02/06/2026;Farmácia;-20,00;2");

        resultado.Transacoes.Select(t => t.Valor).Should().Equal(-10m, -20m);
        resultado.LinhasIgnoradas.Should().Be(0);
    }

    [Fact]
    public void FormatoAceito_EstaDescritoNaMensagem()
    {
        ExtratoCsvReader.FormatoAceito.Should().Contain("data").And.Contain("valor");
    }
}
