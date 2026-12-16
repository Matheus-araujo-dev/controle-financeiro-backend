using ControleFinanceiro.Domain.Cadastros.Pessoas;
using ControleFinanceiro.Domain.Financeiro;
using FluentAssertions;

namespace ControleFinanceiro.Domain.Tests.Financeiro;

public sealed class CodigoPagamentoTests
{
    // Exemplo do manual do BR Code (BCB), CRC 1D3D.
    internal const string PixExemplo =
        "00020126580014br.gov.bcb.pix0136123e4567-e12b-12d1-a456-4266554400005204000053039865802BR5913Fulano de Tal6008BRASILIA62070503***63041D3D";

    internal const string PixComValor =
        "00020126330014br.gov.bcb.pix0111123456789095204000053039865406123.455802BR5905TESTE6009SAO PAULO62070503***63048D31";

    internal const string BoletoBancario = "00190500954014481606906809350314337370000000100";
    internal const string BoletoBancarioFormatado = "00190.50095 40144.816069 06809.350314 3 37370000000100";
    internal const string CodigoBarrasBancario = "00193373700000001000500940144816060680935031";

    internal const string Arrecadacao = "858900004609524601791605607593050865831483000010";
    internal const string ArrecadacaoFormatada = "85890000460-9 52460179160-5 60759305086-5 83148300001-0";
    internal const string CodigoBarrasArrecadacao = "85890000460524601791606075930508683148300001";
    internal const string ArrecadacaoModulo10 = "836200000005667800481000180975657313001589636081";

    [Fact]
    public void Analisar_PixCopiaECola_ValidaCrcEExtraiDados()
    {
        var codigo = CodigoPagamento.Analisar("  " + PixExemplo + "\n");

        codigo.Tipo.Should().Be(TipoCodigoPagamento.PixCopiaECola);
        codigo.Valor.Should().Be(PixExemplo);
        codigo.ObterNomeRecebedor().Should().Be("Fulano de Tal");
        codigo.ObterValor().Should().BeNull();
        codigo.ObterVencimento(new DateOnly(2026, 1, 1)).Should().BeNull();
    }

    [Fact]
    public void Analisar_PixComValor_ExtraiValor()
    {
        CodigoPagamento.Analisar(PixComValor).ObterValor().Should().Be(123.45m);
    }

    [Theory]
    [InlineData("00020126580014br.gov.bcb.pix0136123e4567-e12b-12d1-a456-4266554400005204000053039865802BR5913Fulano de Tal6008BRASILIA62070503***63041D3E", "CRC")]
    [InlineData("000201265800", "CRC")]
    [InlineData("0002012699XX6304ABCD", "CRC")]
    public void Analisar_PixInvalido_Recusa(string entrada, string trecho)
    {
        var acao = () => CodigoPagamento.Analisar(entrada);

        acao.Should().Throw<ArgumentException>().WithMessage($"*{trecho}*");
    }

    [Fact]
    public void Analisar_PixComCrcCertoMasEstruturaQuebrada_Recusa()
    {
        var payload = "000201XX99" + new string('A', 30) + "6304";
        var completo = payload + CodigoPagamento.Crc16(payload);

        var acao = () => CodigoPagamento.Analisar(completo);

        acao.Should().Throw<ArgumentException>().WithMessage("*estrutura*");
    }

    [Fact]
    public void Analisar_LinhaDigitavelBancaria_NormalizaEValida()
    {
        var codigo = CodigoPagamento.Analisar(BoletoBancarioFormatado);

        codigo.Tipo.Should().Be(TipoCodigoPagamento.BoletoBancario);
        codigo.Valor.Should().Be(BoletoBancario);
        codigo.ObterValor().Should().Be(1.00m);
        codigo.ObterVencimento(new DateOnly(2008, 1, 10)).Should().Be(new DateOnly(2007, 12, 31));
        codigo.ObterVencimento(new DateOnly(2032, 8, 1)).Should().Be(new DateOnly(2032, 8, 21));
        codigo.ObterNomeRecebedor().Should().BeNull();
    }

    [Fact]
    public void Analisar_CodigoDeBarrasBancario_ConverteParaLinhaDigitavel()
    {
        CodigoPagamento.Analisar(CodigoBarrasBancario).Valor.Should().Be(BoletoBancario);
    }

    [Theory]
    [InlineData("00190500944014481606906809350314337370000000100", "campos")]
    [InlineData("00190500954014481606906809350314237370000000100", "geral")]
    [InlineData("00193373710000001000500940144816060680935031", "barras")]
    public void Analisar_BoletoComDvErrado_Recusa(string entrada, string trecho)
    {
        var acao = () => CodigoPagamento.Analisar(entrada);

        acao.Should().Throw<ArgumentException>().WithMessage(trecho switch
        {
            "campos" => "*campos*",
            "geral" => "*geral*",
            _ => "*Código de barras*"
        });
    }

    [Fact]
    public void Analisar_BoletoSemFatorESemValor_NaoInventaDados()
    {
        // Campo livre e banco do exemplo, fator 0000 e valor zero (DVs recalculados).
        var barrasSemDv = "0019" + "0000" + "0000000000" + "0500940144816060680935031";
        var dv = CodigoPagamento.DvGeralBancario(barrasSemDv.Insert(4, "0"));
        var codigo = CodigoPagamento.Analisar(barrasSemDv.Insert(4, dv.ToString(System.Globalization.CultureInfo.InvariantCulture)));

        codigo.ObterValor().Should().BeNull();
        codigo.ObterVencimento(new DateOnly(2026, 1, 1)).Should().BeNull();
    }

    [Fact]
    public void Analisar_Arrecadacao_Modulo11_ValidaEExtraiValor()
    {
        var codigo = CodigoPagamento.Analisar(ArrecadacaoFormatada);

        codigo.Tipo.Should().Be(TipoCodigoPagamento.BoletoArrecadacao);
        codigo.Valor.Should().Be(Arrecadacao);
        codigo.ObterValor().Should().Be(46052.46m);
        codigo.ObterVencimento(new DateOnly(2026, 1, 1)).Should().BeNull();
    }

    [Fact]
    public void Analisar_Arrecadacao_Modulo10_Valida()
    {
        var codigo = CodigoPagamento.Analisar(ArrecadacaoModulo10);

        codigo.Tipo.Should().Be(TipoCodigoPagamento.BoletoArrecadacao);
        codigo.ObterValor().Should().Be(66.78m);
    }

    [Fact]
    public void Analisar_CodigoDeBarrasArrecadacao_ConverteParaLinha()
    {
        CodigoPagamento.Analisar(CodigoBarrasArrecadacao).Valor.Should().Be(Arrecadacao);
    }

    [Theory]
    [InlineData("858900004608524601791605607593050865831483000010", "bloco 1")]
    [InlineData("758900004609524601791605607593050865831483000010", "começar com 8")]
    [InlineData("85590000460524601791606075930508683148300001", "identificador")]
    [InlineData("85890000461524601791606075930508683148300001", "geral")]
    public void Analisar_ArrecadacaoInvalida_Recusa(string entrada, string trecho)
    {
        var acao = () => CodigoPagamento.Analisar(entrada);

        acao.Should().Throw<ArgumentException>().WithMessage($"*{trecho}*");
    }

    [Fact]
    public void ObterValor_ArrecadacaoComValorDeReferencia_RetornaNulo()
    {
        var semDv = "8270" + "00000004609524601791606075930508683148300001"[..40];
        var barras = semDv[..3] + CodigoPagamento.Modulo10(semDv[..3] + semDv[4..]) + semDv[4..];

        CodigoPagamento.Analisar(barras).ObterValor().Should().BeNull();
    }

    [Theory]
    [InlineData("529.982.247-25", "52998224725", TipoChavePixCodigo.Cpf)]
    [InlineData("11.444.777/0001-61", "11444777000161", TipoChavePixCodigo.Cnpj)]
    [InlineData("Fulano@Exemplo.com.br", "fulano@exemplo.com.br", TipoChavePixCodigo.Email)]
    [InlineData("+55 (11) 98765-4321", "+5511987654321", TipoChavePixCodigo.Telefone)]
    [InlineData("(11) 98765-4321", "+5511987654321", TipoChavePixCodigo.Telefone)]
    [InlineData("5511987654321", "+5511987654321", TipoChavePixCodigo.Telefone)]
    [InlineData("123E4567-E12B-12D1-A456-426655440000", "123e4567-e12b-12d1-a456-426655440000", TipoChavePixCodigo.Aleatoria)]
    public void Analisar_ChavePix_DetectaTipoENormaliza(string entrada, string esperado, TipoChavePixCodigo tipo)
    {
        var codigo = CodigoPagamento.Analisar(entrada);

        codigo.Tipo.Should().Be(TipoCodigoPagamento.ChavePix);
        codigo.TipoChavePix.Should().Be(tipo);
        codigo.Valor.Should().Be(esperado);
        codigo.ObterValor().Should().BeNull();
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    [InlineData("12345")]
    [InlineData("111.111.111-11")]
    [InlineData("+55 1")]
    [InlineData("nao-e-codigo")]
    [InlineData("a@b")]
    public void Analisar_Irreconhecivel_Recusa(string? entrada)
    {
        CodigoPagamento.TentarAnalisar(entrada, out var codigo, out var erro).Should().BeFalse();
        codigo.Should().BeNull();
        erro.Should().NotBeNullOrWhiteSpace().And.NotContain("Parameter");
    }

    [Fact]
    public void Analisar_Longo_Recusa()
    {
        var acao = () => CodigoPagamento.Analisar(new string('1', CodigoPagamento.TamanhoMaximo + 1));

        acao.Should().Throw<ArgumentException>().WithMessage("*excede*");
    }

    [Fact]
    public void ProcurarEmTexto_AchaBoletosEPixNoMeioDoTexto()
    {
        var texto = $"""
            Pague até 31/12. Valor R$ 1,00
            Linha: {BoletoBancarioFormatado} Banco
            Conta de luz {ArrecadacaoFormatada}
            Pix: {PixExemplo[..60]}
            {PixExemplo[60..]}
            Repetido {BoletoBancario}
            """;

        var achados = CodigoPagamento.ProcurarEmTexto(texto);

        achados.Select(x => x.Valor).Should().BeEquivalentTo([BoletoBancario, Arrecadacao, PixExemplo]);
    }

    [Fact]
    public void ProcurarEmTexto_SemCodigo_Vazio()
    {
        CodigoPagamento.ProcurarEmTexto(null).Should().BeEmpty();
        CodigoPagamento.ProcurarEmTexto("nada aqui 123 456").Should().BeEmpty();
    }

    [Theory]
    [InlineData(TipoCodigoPagamento.PixCopiaECola, "Pix copia e cola")]
    [InlineData(TipoCodigoPagamento.ChavePix, "Chave Pix")]
    [InlineData(TipoCodigoPagamento.BoletoBancario, "Boleto")]
    [InlineData(TipoCodigoPagamento.BoletoArrecadacao, "Boleto de concessionária/tributo")]
    [InlineData((TipoCodigoPagamento)99, "99")]
    public void DescreverTipo(TipoCodigoPagamento tipo, string esperado) =>
        CodigoPagamento.DescreverTipo(tipo).Should().Be(esperado);

    [Fact]
    public void RegraRecorrencia_GuardaCodigoPorCompetencia()
    {
        var regra = RegraRecorrencia.Criar(TipoLancamentoRecorrencia.ContaPagar, TipoPeriodicidadeRecorrencia.Mensal,
            TipoDiaRecorrencia.DiaFixo, 10, new DateOnly(2026, 1, 10), null, true, null, "{}");

        regra.CodigosPagamento.Should().BeEmpty();
        regra.DefinirCodigoPagamento(new DateOnly(2026, 3, 15), CodigoPagamento.Analisar(BoletoBancario));
        regra.DefinirCodigoPagamento(new DateOnly(2026, 2, 1), CodigoPagamento.Analisar(PixExemplo));

        regra.ObterCodigoPagamento(new DateOnly(2026, 3, 1)).Should().Be(BoletoBancario);
        regra.ObterCodigoPagamento(new DateOnly(2026, 4, 1)).Should().BeNull();
        regra.CodigosPagamento.Keys.Should().Equal("2026-02", "2026-03");

        regra.DefinirCodigoPagamento(new DateOnly(2026, 3, 1), null);
        regra.DefinirCodigoPagamento(new DateOnly(2026, 2, 1), null);
        regra.CodigosPagamentoJson.Should().BeNull();
    }

    [Fact]
    public void Pessoa_ChavePixPadrao_MarcadaOuUnica()
    {
        var pessoa = Pessoa.Criar("Fornecedor", TipoPessoa.Juridica, null, null, null, null,
            [ChavePixPlano.Create(TipoChavePix.Email, "a@b.com")], ativo: true);
        pessoa.ChavePixPadrao!.Chave.Should().Be("a@b.com");

        var semPadrao = () => pessoa.SubstituirChavesPix([
            ChavePixPlano.Create(TipoChavePix.Email, "a@b.com"),
            ChavePixPlano.Create(TipoChavePix.CpfCnpj, "529.982.247-25")]);
        semPadrao.Should().Throw<ArgumentException>().WithMessage("*marque qual é a padrão*");

        pessoa.SubstituirChavesPix([
            ChavePixPlano.Create(TipoChavePix.Email, "a@b.com"),
            ChavePixPlano.Create(TipoChavePix.CpfCnpj, "529.982.247-25", padrao: true)]);
        pessoa.ChavePixPadrao!.Chave.Should().Be("52998224725");

        var duas = () => pessoa.SubstituirChavesPix([
            ChavePixPlano.Create(TipoChavePix.Email, "a@b.com", padrao: true),
            ChavePixPlano.Create(TipoChavePix.CpfCnpj, "529.982.247-25", padrao: true)]);
        duas.Should().Throw<ArgumentException>().WithMessage("*padrão*");
    }
}
