using System.Data.Common;
using ControleFinanceiro.Application.Conciliacao;
using ControleFinanceiro.Application.Financeiro.Importacao;
using ControleFinanceiro.Domain.Cadastros.Cartoes;
using ControleFinanceiro.Domain.Conciliacao;
using FluentAssertions;

namespace ControleFinanceiro.Application.Tests.Conciliacao;

public sealed class ImportacaoFaturaRegrasTests
{
    // Fecha dia 10, vence dia 20: compra até dia 9 cai na fatura do próprio mês.
    private static readonly Cartao Cartao = Cartao.Criar("Cartao", "Visa", "4242", 10, 20, null, null, true);

    private static CsvFaturaItem Item(int mes, int dia, decimal valor = 10m, int parcela = 1, int parcelas = 1) =>
        new(new DateOnly(2026, mes, dia), "LOJA", valor, null, parcela, parcelas);

    [Fact]
    public void InferirVencimento_ValeAFaturaMaisVotadaPelasComprasAVista()
    {
        var itens = new[] { Item(4, 5), Item(4, 8), Item(3, 28), Item(4, 12) };

        AberturaRevisaoFaturaAppService.InferirVencimento(itens, Cartao).Should().Be(new DateOnly(2026, 4, 20));
    }

    [Fact]
    public void InferirVencimento_ParcelasNaoVotamQuandoHaCompraAVista()
    {
        // A parcela 3/10 traz a data da compra original (fevereiro) em alguns bancos e a do mês em outros.
        var itens = new[] { Item(4, 5), Item(2, 3, parcela: 3, parcelas: 10), Item(2, 4, parcela: 5, parcelas: 6) };

        AberturaRevisaoFaturaAppService.InferirVencimento(itens, Cartao).Should().Be(new DateOnly(2026, 4, 20));
    }

    [Fact]
    public void InferirVencimento_SoParcelas_SupoeADataDaCompraOriginal()
    {
        var itens = new[] { Item(2, 5, parcela: 3, parcelas: 10) };

        AberturaRevisaoFaturaAppService.InferirVencimento(itens, Cartao).Should().Be(new DateOnly(2026, 4, 20));
    }

    [Theory]
    [InlineData("fatura.PDF", FormatoArquivo.Pdf)]
    [InlineData("fatura.csv", FormatoArquivo.Csv)]
    [InlineData("fatura.txt", FormatoArquivo.Csv)]
    [InlineData("fatura.ofx", FormatoArquivo.Ofx)]
    public void IdentificarFormato_PelaExtensao(string nome, FormatoArquivo esperado)
    {
        ImportacaoFaturaAppService.IdentificarFormato(nome).Should().Be(esperado);
    }

    [Theory]
    [InlineData("fatura.xlsx")]
    [InlineData("fatura")]
    [InlineData(null)]
    public void IdentificarFormato_ExtensaoDesconhecida_Nulo(string? nome)
    {
        ImportacaoFaturaAppService.IdentificarFormato(nome).Should().BeNull();
    }

    [Fact]
    public void LimiteBytes_PdfTemTetoMaiorQueTexto()
    {
        ImportacaoFaturaAppService.LimiteBytes(FormatoArquivo.Pdf).Should().Be(PdfFaturaUpload.MaxBytes);
        ImportacaoFaturaAppService.LimiteBytes(FormatoArquivo.Csv).Should().Be(PdfFaturaUpload.MaxBytesTexto);
        ImportacaoFaturaAppService.LimiteBytes(FormatoArquivo.Ofx).Should().Be(PdfFaturaUpload.MaxBytesTexto);
    }

    [Theory]
    [InlineData("40001", true)]
    [InlineData("40P01", true)]
    [InlineData("23505", false)]
    public void ConflitoDeSerializacao_EhReconhecidoEmQualquerNivelDaExcecao(string sqlState, bool esperado)
    {
        var excecao = new InvalidOperationException("transitório", new InvalidOperationException("save", new ErroDeBanco(sqlState)));

        ContextoSessaoFatura.EhConflitoDeSerializacao(excecao).Should().Be(esperado);
        ContextoSessaoFatura.EhConflitoDeSerializacao(new InvalidOperationException("outro")).Should().BeFalse();
        ContextoSessaoFatura.EhConflitoDeSerializacao(null).Should().BeFalse();
    }

    private sealed class ErroDeBanco(string sqlState) : DbException("erro")
    {
        public override string? SqlState => sqlState;
    }
}
