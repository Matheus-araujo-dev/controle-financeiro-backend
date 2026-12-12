using System.Text;
using ControleFinanceiro.Application.Conciliacao;
using ControleFinanceiro.Domain.Conciliacao;
using ControleFinanceiro.Domain.Financeiro;
using FluentAssertions;

namespace ControleFinanceiro.Application.Tests.Conciliacao;

public sealed class ConciliacaoOfxEScoreTests
{
    // OFX 1.x SGML típico de banco brasileiro: uma tag por linha, sem fechamento das tags-folha.
    private const string OfxSgmlMultilinha = """
        OFXHEADER:100
        DATA:OFXSGML
        VERSION:102
        SECURITY:NONE
        ENCODING:USASCII
        CHARSET:1252
        COMPRESSION:NONE
        OLDFILEUID:NONE
        NEWFILEUID:NONE

        <OFX>
        <SIGNONMSGSRSV1>
        <SONRS>
        <STATUS>
        <CODE>0
        <SEVERITY>INFO
        </STATUS>
        <DTSERVER>20260610120000[-03:EST]
        <LANGUAGE>POR
        </SONRS>
        </SIGNONMSGSRSV1>
        <BANKMSGSRSV1>
        <STMTTRNRS>
        <TRNUID>1001
        <STMTRS>
        <CURDEF>BRL
        <BANKTRANLIST>
        <DTSTART>20260601
        <DTEND>20260610
        <STMTTRN>
        <TRNTYPE>DEBIT
        <DTPOSTED>20260602120000[-03:EST]
        <TRNAMT>-150.00
        <FITID>202606020001
        <CHECKNUM>0001
        <MEMO>PAGTO CONTA LUZ & GAS
        </STMTTRN>
        <STMTTRN>
        <TRNTYPE>CREDIT
        <DTPOSTED>20260605
        <TRNAMT>2500.00
        <FITID>202606050001
        <MEMO>SALARIO
        </STMTTRN>
        </BANKTRANLIST>
        </STMTRS>
        </STMTTRNRS>
        </BANKMSGSRSV1>
        </OFX>
        """;

    [Fact]
    public void ParseOfx_SgmlMultilinha_DeveLerTodasAsTransacoesComSinal()
    {
        using var buffer = new MemoryStream(Encoding.ASCII.GetBytes(OfxSgmlMultilinha));

        var transacoes = ConciliacaoAppService.ParseOfx(buffer);

        transacoes.Should().HaveCount(2);
        transacoes[0].Data.Should().Be(new DateOnly(2026, 6, 2));
        transacoes[0].Valor.Should().Be(-150.00m);
        transacoes[0].Descricao.Should().Be("PAGTO CONTA LUZ & GAS");
        transacoes[0].Documento.Should().Be("0001");
        transacoes[1].Valor.Should().Be(2500.00m);
        transacoes[1].Descricao.Should().Be("SALARIO");
    }

    [Fact]
    public void ParseOfx_XmlIndentado_DeveLerTransacoes()
    {
        const string ofx = """
            <?xml version="1.0" encoding="UTF-8"?>
            <?OFX OFXHEADER="200" VERSION="220"?>
            <OFX>
              <BANKMSGSRSV1>
                <STMTTRNRS>
                  <STMTRS>
                    <BANKTRANLIST>
                      <STMTTRN>
                        <TRNTYPE>DEBIT</TRNTYPE>
                        <DTPOSTED>20260603</DTPOSTED>
                        <TRNAMT>-42.90</TRNAMT>
                        <MEMO>PADARIA &amp; CAFE</MEMO>
                      </STMTTRN>
                    </BANKTRANLIST>
                  </STMTRS>
                </STMTTRNRS>
              </BANKMSGSRSV1>
            </OFX>
            """;
        using var buffer = new MemoryStream(Encoding.UTF8.GetBytes(ofx));

        var transacoes = ConciliacaoAppService.ParseOfx(buffer);

        transacoes.Should().ContainSingle();
        transacoes[0].Valor.Should().Be(-42.90m);
        transacoes[0].Descricao.Should().Be("PADARIA & CAFE");
    }

    [Fact]
    public void ParseOfx_Charset1252_DeveDecodificarAcentos()
    {
        var ofx = "OFXHEADER:100\r\nCHARSET:1252\r\n\r\n<OFX>\r\n<STMTTRN>\r\n<TRNTYPE>DEBIT\r\n<DTPOSTED>20260603\r\n<TRNAMT>-10,00\r\n<MEMO>FARMÁCIA SÃO JOÃO\r\n</STMTTRN>\r\n</OFX>";
        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
        using var buffer = new MemoryStream(Encoding.GetEncoding(1252).GetBytes(ofx));

        var transacoes = ConciliacaoAppService.ParseOfx(buffer);

        transacoes.Should().ContainSingle().Which.Descricao.Should().Be("FARMÁCIA SÃO JOÃO");
    }

    [Fact]
    public void SugerirMatches_DebitoDoExtrato_DeveCasarComSaidaDeMesmoValor()
    {
        var contaBancariaId = Guid.NewGuid();
        var data = new DateOnly(2026, 6, 2);
        var saida = MovimentacaoFinanceira.CriarLiquidacaoContaPagar(
            Guid.NewGuid(), contaBancariaId, data, 150m, StatusMovimentacao.EfetivadaId, null);
        var entrada = MovimentacaoFinanceira.CriarEntradaTransferencia(Guid.NewGuid(), contaBancariaId, data, 150m, null);
        var conciliacao = CriarConciliacao(contaBancariaId, ItemConciliacao.Criar(data, "PAGTO", -150m, null));

        ConciliacaoAppService.SugerirMatches(conciliacao, [entrada, saida]);

        var item = conciliacao.Itens.Single();
        item.SugestaoMovimentacaoId.Should().Be(saida.Id);
        item.ScoreSugestao.Should().BeGreaterThanOrEqualTo(0.6m);
    }

    [Fact]
    public void SugerirMatches_CreditoDoExtrato_NaoDeveCasarComSaida()
    {
        var contaBancariaId = Guid.NewGuid();
        var data = new DateOnly(2026, 6, 2);
        var saida = MovimentacaoFinanceira.CriarLiquidacaoContaPagar(
            Guid.NewGuid(), contaBancariaId, data, 150m, StatusMovimentacao.EfetivadaId, null);
        var conciliacao = CriarConciliacao(contaBancariaId, ItemConciliacao.Criar(data, "ESTORNO", 150m, null));

        ConciliacaoAppService.SugerirMatches(conciliacao, [saida]);

        conciliacao.Itens.Single().SugestaoMovimentacaoId.Should().BeNull();
    }

    [Fact]
    public void SugerirMatches_MesmaMovimentacao_NaoDeveSerSugeridaParaDoisItens()
    {
        var contaBancariaId = Guid.NewGuid();
        var data = new DateOnly(2026, 6, 2);
        var saida = MovimentacaoFinanceira.CriarLiquidacaoContaPagar(
            Guid.NewGuid(), contaBancariaId, data, 80m, StatusMovimentacao.EfetivadaId, null);
        var conciliacao = CriarConciliacao(
            contaBancariaId,
            ItemConciliacao.Criar(data, "MERCADO", -80m, null),
            ItemConciliacao.Criar(data.AddDays(1), "MERCADO", -80m, null));

        ConciliacaoAppService.SugerirMatches(conciliacao, [saida]);

        conciliacao.Itens.Count(i => i.SugestaoMovimentacaoId == saida.Id).Should().Be(1);
        conciliacao.Itens.Single(i => i.SugestaoMovimentacaoId == saida.Id).Data.Should().Be(data);
    }

    private static Domain.Conciliacao.Conciliacao CriarConciliacao(Guid contaBancariaId, params ItemConciliacao[] itens) =>
        Domain.Conciliacao.Conciliacao.Criar(
            "extrato.ofx", FormatoArquivo.Ofx, contaBancariaId,
            itens.Min(i => i.Data), itens.Max(i => i.Data), itens);
}
