using ControleFinanceiro.Application.FinanceAI.Agente.Operacoes;
using ControleFinanceiro.Application.Financeiro.CodigosPagamento;
using ControleFinanceiro.Application.Financeiro.ContasPagar;
using ControleFinanceiro.Contracts.Financeiro.Common;
using ControleFinanceiro.Domain.Cadastros.Pessoas;
using ControleFinanceiro.Domain.Financeiro;
using FluentAssertions;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

namespace ControleFinanceiro.Application.Tests.Financeiro.CodigosPagamento;

public sealed class CodigoPagamentoExtracaoServiceTests
{
    private const string Pix =
        "00020126580014br.gov.bcb.pix0136123e4567-e12b-12d1-a456-4266554400005204000053039865802BR5913Fulano de Tal6008BRASILIA62070503***63041D3D";
    private const string Boleto = "00190500954014481606906809350314337370000000100";

    private static readonly CodigoPagamentoExtracaoService Servico = new(new Relogio(new DateTime(2008, 1, 2, 12, 0, 0, DateTimeKind.Utc)));

    private static MemoryStream Pdf(params string[][] paginas)
    {
        var builder = new PdfDocumentBuilder();
        var fonte = builder.AddStandard14Font(Standard14Font.Helvetica);
        foreach (var linhas in paginas)
        {
            var pagina = builder.AddPage(PageSize.A4);
            for (var n = 0; n < linhas.Length; n++)
                pagina.AddText(linhas[n], 9, new PdfPoint(20, 800 - (n * 14)), fonte);
        }
        return new MemoryStream(builder.Build());
    }

    [Fact]
    public void Extrair_Pdf_AchaLinhaDigitavelComValorEVencimento()
    {
        using var pdf = Pdf(
            ["Boleto de teste", "Vencimento 31/12/2007", "00190.50095 40144.816069 06809.350314 3 37370000000100"],
            ["Pagina sem codigo"]);

        var resultado = Servico.Extrair(pdf, null);

        var candidato = resultado.Candidatos.Should().ContainSingle().Subject;
        candidato.Codigo.Should().Be(Boleto);
        candidato.Tipo.Should().Be("BOLETO_BANCARIO");
        candidato.Valor.Should().Be(1.00m);
        candidato.Vencimento.Should().Be(new DateOnly(2007, 12, 31));
        candidato.Fonte.Should().Be(CodigoPagamentoExtracaoService.FonteTextoPdf);
        candidato.Pagina.Should().Be(1);
        resultado.Avisos.Should().BeEmpty();
    }

    [Fact]
    public void Extrair_TextosInformados_AceitaQrDecodificadoETextoLivre()
    {
        var resultado = Servico.Extrair(null, [Pix, $"linha {Boleto} fim", "  ", "lixo"]);

        resultado.Candidatos.Select(x => x.Tipo).Should().BeEquivalentTo(["PIX_COPIA_E_COLA", "BOLETO_BANCARIO"]);
        resultado.Candidatos.First().NomeRecebedor.Should().Be("Fulano de Tal");
        resultado.Candidatos.Should().OnlyContain(x => x.Fonte == CodigoPagamentoExtracaoService.FonteInformado && x.Pagina == null);
    }

    [Fact]
    public void Extrair_SemNada_AvisaParaColarManualmente()
    {
        using var pdf = Pdf(["Nada para pagar"]);

        var resultado = Servico.Extrair(pdf, null);

        resultado.Candidatos.Should().BeEmpty();
        resultado.Avisos.Should().ContainSingle().Which.Should().Contain("manualmente");
    }

    [Fact]
    public void Extrair_MuitasPaginas_LimitaEAvisa()
    {
        var paginas = Enumerable.Range(0, CodigoPagamentoExtracaoService.MaximoPaginas + 1).Select(_ => new[] { "x" }).ToArray();
        using var pdf = Pdf(paginas);

        Servico.Extrair(pdf, null).Avisos.Should().Contain(x => x.Contains("primeiras"));
    }

    [Fact]
    public void Extrair_ArquivoQueNaoEhPdf_ErroDeValidacao()
    {
        using var lixo = new MemoryStream("isto nao e pdf"u8.ToArray());

        var acao = () => Servico.Extrair(lixo, null);

        acao.Should().Throw<Exception>().Which.Message.Should().NotBeNull();
    }

    [Fact]
    public void Analisar_DevolveTipoValorOuErro()
    {
        var ok = Servico.Analisar(new AnalisarCodigoPagamentoRequest("00190.50095 40144.816069 06809.350314 3 37370000000100"));
        ok.Valido.Should().BeTrue();
        ok.Codigo.Should().Be(Boleto);
        ok.TipoDescricao.Should().Be("Boleto");
        ok.Valor.Should().Be(1m);

        var erro = Servico.Analisar(new AnalisarCodigoPagamentoRequest("abc"));
        erro.Valido.Should().BeFalse();
        erro.Erro.Should().Contain("não reconhecido");
    }

    [Theory]
    [InlineData(TipoCodigoPagamento.PixCopiaECola, "PIX_COPIA_E_COLA")]
    [InlineData(TipoCodigoPagamento.ChavePix, "CHAVE_PIX")]
    [InlineData(TipoCodigoPagamento.BoletoBancario, "BOLETO_BANCARIO")]
    [InlineData(TipoCodigoPagamento.BoletoArrecadacao, "BOLETO_ARRECADACAO")]
    [InlineData((TipoCodigoPagamento)42, "42")]
    public void TipoContrato(TipoCodigoPagamento tipo, string esperado) =>
        CodigoPagamentoContaHelper.TipoContrato(tipo).Should().Be(esperado);

    [Fact]
    public void Montar_CodigoDaContaTemPrioridade_SenaoChavePadraoDoRecebedor()
    {
        var pessoa = Pessoa.Criar("Loja", TipoPessoa.Juridica, null, null, null, null,
            [ChavePixPlano.Create(TipoChavePix.Telefone, "(11) 98765-4321")], ativo: true);
        var chave = pessoa.ChavesPix.Single();

        var daConta = CodigoPagamentoContaHelper.Montar(Boleto, TipoCodigoPagamento.BoletoBancario, chave);
        daConta.OrigemEfetivo.Should().Be(CodigoPagamentoContaHelper.OrigemConta);
        daConta.CodigoEfetivo.Should().Be(Boleto);

        var daPessoa = CodigoPagamentoContaHelper.Montar(null, null, chave);
        daPessoa.Codigo.Should().BeNull();
        daPessoa.CodigoEfetivo.Should().Be("+5511987654321");
        daPessoa.TipoEfetivo.Should().Be("CHAVE_PIX");
        daPessoa.OrigemEfetivo.Should().Be(CodigoPagamentoContaHelper.OrigemPessoa);

        var internacional = Pessoa.Criar("Loja", TipoPessoa.Juridica, null, null, null, null,
            [ChavePixPlano.Create(TipoChavePix.Telefone, "+55 11 98765-4321")], ativo: true).ChavesPix.Single();
        CodigoPagamentoContaHelper.Montar(null, null, internacional).CodigoEfetivo.Should().Be("+5511987654321");

        var email = Pessoa.Criar("Loja", TipoPessoa.Juridica, null, null, null, null,
            [ChavePixPlano.Create(TipoChavePix.Email, "x@y.com")], ativo: true).ChavesPix.Single();
        CodigoPagamentoContaHelper.Montar(null, null, email).CodigoEfetivo.Should().Be("x@y.com");

        var nenhum = CodigoPagamentoContaHelper.Montar(null, null, null);
        nenhum.CodigoEfetivo.Should().BeNull();
        CodigoPagamentoOperacao.Descrever(nenhum).Should().BeNull();
        CodigoPagamentoOperacao.Descrever(daPessoa).Should().NotBeNull();
        CodigoPagamentoOperacao.Descrever(daConta).Should().NotBeNull();
    }

    [Fact]
    public void Interpretar_VazioEhSemCodigo_InvalidoLanca()
    {
        CodigoPagamentoContaHelper.Interpretar(" ").Should().BeNull();
        CodigoPagamentoContaHelper.Interpretar(Pix)!.Tipo.Should().Be(TipoCodigoPagamento.PixCopiaECola);
        var acao = () => CodigoPagamentoContaHelper.Interpretar("xyz");
        acao.Should().Throw<ArgumentException>();
    }

    private sealed class Relogio(DateTime utcNow) : SharedKernel.Abstractions.IClock
    {
        public DateTime UtcNow => utcNow;
    }
}
