using System.Net;
using System.Text;
using System.Text.Json;
using ClosedXML.Excel;
using ControleFinanceiro.Application.Common.Exceptions;
using ControleFinanceiro.Application.FinanceAI;
using ControleFinanceiro.Infrastructure.FinanceAI;
using ControleFinanceiro.Infrastructure.Identity;
using DocumentFormat.OpenXml.Packaging;
using FluentAssertions;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace ControleFinanceiro.Infrastructure.Tests.FinanceAI;

/// <summary>TST-06: serviços de infraestrutura do agente e da autenticação que estavam sem nenhum teste.</summary>
public sealed class LlmApiKeyProtectorTests
{
    private static LlmApiKeyProtector Criar(IDataProtectionProvider? provider = null) =>
        new(provider ?? new EphemeralDataProtectionProvider(), NullLogger<LlmApiKeyProtector>.Instance);

    [Fact]
    public void ProtegerEDesproteger_DevolveAChaveOriginalSemGuardarEmClaro()
    {
        var protector = Criar();

        var protegido = protector.Protect("sk-chave-secreta");

        protegido.Should().NotContain("sk-chave-secreta");
        protector.Unprotect(protegido).Should().Be("sk-chave-secreta");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Desproteger_Vazio_DevolveNull(string? valor) => Criar().Unprotect(valor).Should().BeNull();

    [Fact]
    public void Desproteger_ValorDeOutrasChaves_DevolveNullEmVezDeLancar()
    {
        var protegidoPorOutroHost = Criar().Protect("sk-chave");

        Criar().Unprotect(protegidoPorOutroHost).Should().BeNull();
        Criar().Unprotect("lixo-que-nao-e-base64").Should().BeNull();
    }
}

public sealed class WhatsappOutboundServiceTests
{
    private sealed class HandlerFake(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        public List<(HttpRequestMessage Request, string Corpo)> Recebidas { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var corpo = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
            Recebidas.Add((request, corpo));
            return responder(request);
        }
    }

    private static (WhatsappOutboundService Servico, HandlerFake Handler) Criar(Func<HttpRequestMessage, HttpResponseMessage> responder)
    {
        var handler = new HandlerFake(responder);
        var client = new HttpClient(handler) { BaseAddress = new Uri("http://bridge.local") };
        return (new WhatsappOutboundService(client, NullLogger<WhatsappOutboundService>.Instance), handler);
    }

    [Fact]
    public async Task Enviar_PostaTelefoneETextoNoBridge()
    {
        var (servico, handler) = Criar(_ => new HttpResponseMessage(HttpStatusCode.OK));

        await servico.EnviarAsync("5511999990000", "Olá", default);

        var (request, corpo) = handler.Recebidas.Should().ContainSingle().Subject;
        request.Method.Should().Be(HttpMethod.Post);
        request.RequestUri!.AbsolutePath.Should().Be("/enviar");
        using var json = JsonDocument.Parse(corpo);
        json.RootElement.GetProperty("telefone").GetString().Should().Be("5511999990000");
        json.RootElement.GetProperty("texto").GetString().Should().Be("Olá");
    }

    [Fact]
    public async Task EnviarMidia_PostaConteudoEMetadados()
    {
        var (servico, handler) = Criar(_ => new HttpResponseMessage(HttpStatusCode.OK));

        await servico.EnviarMidiaAsync("5511", "documento", "QUJD", "application/pdf", "relatorio.pdf", "segue", default);

        var (request, corpo) = handler.Recebidas.Should().ContainSingle().Subject;
        request.RequestUri!.AbsolutePath.Should().Be("/enviar-midia");
        using var json = JsonDocument.Parse(corpo);
        json.RootElement.GetProperty("base64").GetString().Should().Be("QUJD");
        json.RootElement.GetProperty("mimeType").GetString().Should().Be("application/pdf");
        json.RootElement.GetProperty("nomeArquivo").GetString().Should().Be("relatorio.pdf");
        json.RootElement.GetProperty("legenda").GetString().Should().Be("segue");
    }

    [Fact]
    public async Task Enviar_BridgeComErroOuFora_NaoPropagaExcecao()
    {
        var (comErro, _) = Criar(_ => new HttpResponseMessage(HttpStatusCode.BadGateway) { Content = new StringContent("fora") });
        var (fora, _) = Criar(_ => throw new HttpRequestException("conexão recusada"));

        await comErro.Invoking(s => s.EnviarAsync("1", "x", default)).Should().NotThrowAsync();
        await fora.Invoking(s => s.EnviarAsync("1", "x", default)).Should().NotThrowAsync();
        await fora.Invoking(s => s.EnviarMidiaAsync("1", "imagem", "AA", "image/png", null, null, default)).Should().NotThrowAsync();
    }

    [Fact]
    public async Task ObterQr_LeStatusEQrDoBridge()
    {
        var (servico, _) = Criar(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"status":"qr","qr":"2@abc"}""", Encoding.UTF8, "application/json")
        });

        var qr = await servico.ObterQrAsync(default);

        qr.Should().Be(new WhatsappBridgeQrResponse("qr", "2@abc"));
    }

    [Fact]
    public async Task ObterQr_ErroDoBridge_DevolveStatusError()
    {
        var (comErro, _) = Criar(_ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        var (fora, _) = Criar(_ => throw new HttpRequestException("fora"));

        (await comErro.ObterQrAsync(default)).Should().Be(new WhatsappBridgeQrResponse("error", null));
        (await fora.ObterQrAsync(default)).Should().Be(new WhatsappBridgeQrResponse("error", null));
    }
}

public sealed class GoogleTokenValidatorTests
{
    private static GoogleTokenValidator Criar(string clientId) =>
        new(Options.Create(new JwtOptions { GoogleClientId = clientId }), NullLogger<GoogleTokenValidator>.Instance);

    [Fact]
    public async Task Validar_SemClientIdConfigurado_FalhaComoErroDeConfiguracao()
    {
        var validar = () => Criar(" ").ValidateAsync("qualquer", default);

        await validar.Should().ThrowAsync<InvalidOperationException>().WithMessage("*GoogleClientId*");
    }

    [Theory]
    [InlineData("nao-e-jwt")]
    [InlineData("a.b.c")]
    [InlineData("bm90anNvbg.bm90anNvbg.c2ln")]
    [InlineData("")]
    public async Task Validar_TokenMalformado_RecusaComMensagemGenerica(string token)
    {
        var validar = () => Criar("cliente.apps.googleusercontent.com").ValidateAsync(token, default);

        var erro = await validar.Should().ThrowAsync<AuthenticationFailedException>();
        erro.Which.Message.Should().Be("Token do Google inválido ou expirado. Faça login novamente.");
    }
}

public sealed class DocumentReaderServiceTests : IDisposable
{
    private readonly DirectoryInfo _pasta = Directory.CreateTempSubdirectory("leitor-doc-");
    private readonly DocumentReaderService _leitor = new();

    public void Dispose() => _pasta.Delete(recursive: true);

    private string Arquivo(string nome, byte[] conteudo)
    {
        var caminho = Path.Combine(_pasta.FullName, nome);
        File.WriteAllBytes(caminho, conteudo);
        return caminho;
    }

    [Fact]
    public async Task Ler_ArquivoInexistente_Falha()
    {
        var resultado = await _leitor.LerAsync(Path.Combine(_pasta.FullName, "nada.txt"), null, default);

        resultado.Sucesso.Should().BeFalse();
        resultado.MensagemErro.Should().Be("Arquivo não encontrado.");
    }

    [Theory]
    [InlineData("extrato.csv", "csv")]
    [InlineData("extrato.ofx", "ofx")]
    [InlineData("nota.txt", "texto")]
    [InlineData("dados.json", "json")]
    [InlineData("dados.xml", "xml")]
    [InlineData("dados.md", "md")]
    public async Task Ler_Texto_DevolveConteudoFormatoELinhas(string nome, string formato)
    {
        var caminho = Arquivo(nome, Encoding.UTF8.GetBytes("linha 1\nlinha 2\nlinha 3\n"));

        var resultado = await _leitor.LerAsync(caminho, nome, default);

        resultado.Sucesso.Should().BeTrue();
        resultado.FormatoDetectado.Should().Be(formato);
        resultado.Conteudo.Should().Be("linha 1\nlinha 2\nlinha 3");
        resultado.TotalLinhas.Should().BeGreaterThanOrEqualTo(3);
    }

    [Theory]
    [InlineData("vazio.txt")]
    [InlineData("vazio.md")]
    public async Task Ler_TextoVazio_Falha(string nome)
    {
        var resultado = await _leitor.LerAsync(Arquivo(nome, Encoding.UTF8.GetBytes("  \n ")), nome, default);

        resultado.Sucesso.Should().BeFalse();
        resultado.MensagemErro.Should().Be("Arquivo está vazio.");
    }

    [Fact]
    public async Task Ler_Imagem_PedeVision()
    {
        var resultado = await _leitor.LerAsync(Arquivo("foto.bin", [1, 2, 3]), "foto.JPG", default);

        resultado.Sucesso.Should().BeFalse();
        resultado.FormatoDetectado.Should().Be("imagem");
    }

    [Fact]
    public async Task Ler_BinarioDesconhecido_RecusaFormato()
    {
        var resultado = await _leitor.LerAsync(Arquivo("programa.exe", [0x4D, 0x5A, 0x00, 0x00, 0x01]), null, default);

        resultado.Sucesso.Should().BeFalse();
        resultado.FormatoDetectado.Should().Be("exe");
        resultado.MensagemErro.Should().Contain("não suportado");
    }

    [Fact]
    public async Task Ler_PdfSemTexto_PedeImagem()
    {
        var pdf = Encoding.ASCII.GetBytes("%PDF-1.4\n1 0 obj<<>>endobj\ntrailer<<>>\n%%EOF");

        var resultado = await _leitor.LerAsync(Arquivo("scan.pdf", pdf), null, default);

        resultado.Sucesso.Should().BeFalse();
        resultado.FormatoDetectado.Should().Be("pdf");
        resultado.MensagemErro.Should().Contain("escaneado");
    }

    [Fact]
    public async Task Ler_Excel_TranscreveCadaPlanilha()
    {
        var caminho = Path.Combine(_pasta.FullName, "gastos.xlsx");
        using (var workbook = new XLWorkbook())
        {
            var aba = workbook.AddWorksheet("Março");
            aba.Cell(1, 1).Value = "Descrição";
            aba.Cell(1, 2).Value = "Valor";
            aba.Cell(2, 1).Value = "Mercado";
            aba.Cell(2, 2).Value = 150.5;
            workbook.AddWorksheet("Vazia");
            workbook.SaveAs(caminho);
        }

        var resultado = await _leitor.LerAsync(caminho, null, default);

        resultado.Sucesso.Should().BeTrue();
        resultado.FormatoDetectado.Should().Be("excel");
        resultado.TotalLinhas.Should().Be(2);
        resultado.Conteudo.Should().Contain("=== Planilha: Março ===")
            .And.Contain("Descrição | Valor")
            .And.Contain("Mercado | 150")
            .And.Contain("=== Planilha: Vazia ===\n(vazia)".Replace("\n", Environment.NewLine));
    }

    [Fact]
    public async Task Ler_ExcelCorrompido_FalhaSemLancar()
    {
        var resultado = await _leitor.LerAsync(Arquivo("quebrado.xlsx", Encoding.ASCII.GetBytes("não sou zip")), null, default);

        resultado.Sucesso.Should().BeFalse();
        resultado.MensagemErro.Should().StartWith("Erro ao ler Excel");
    }
}

public sealed class ContentGenerationServiceTests
{
    private readonly ContentGenerationService _gerador = new();

    [Fact]
    public async Task GerarExcel_GravaCabecalhoELinhasDeCadaPlanilha()
    {
        var bytes = await _gerador.GerarExcelAsync(new ExcelRequest("Relatório",
        [
            new ExcelSheet("Despesas", ["Descrição", "Valor"], [["Mercado", 150.5], ["Luz", 99]])
        ]), default);

        using var workbook = new XLWorkbook(new MemoryStream(bytes));
        var aba = workbook.Worksheet("Despesas");
        aba.Cell(1, 1).GetString().Should().Be("Descrição");
        aba.Cell(1, 2).GetString().Should().Be("Valor");
        aba.Cell(2, 1).GetString().Should().Be("Mercado");
        aba.Cell(3, 1).GetString().Should().Be("Luz");
    }

    [Fact]
    public async Task GerarPdf_ProduzDocumentoPdf()
    {
        var bytes = await _gerador.GerarPdfAsync(new PdfRequest("Resumo", "Linha 1\nLinha 2", "Março"), default);

        Encoding.ASCII.GetString(bytes, 0, 5).Should().Be("%PDF-");
    }

    [Fact]
    public async Task GerarApresentacao_TemUmSlidePorItem()
    {
        var bytes = await _gerador.GerarApresentacaoAsync(new ApresentacaoRequest("Mês",
        [
            new SlideData("Receitas", "Total 5.000", "falar devagar"),
            new SlideData("Despesas", "Total 3.000")
        ]), default);

        using var documento = PresentationDocument.Open(new MemoryStream(bytes), isEditable: false);
        documento.PresentationPart!.SlideParts.Should().HaveCount(2);
    }

    [Theory]
    [InlineData("pizza")]
    [InlineData("barra")]
    [InlineData("linha")]
    [InlineData("area")]
    [InlineData("outro")]
    public async Task GerarGrafico_ProduzPng(string tipo)
    {
        var bytes = await _gerador.GerarGraficoAsync(new ChartRequest(tipo, "Gastos",
        [
            new ChartDataPoint("Mercado", 300, "#ff0000"),
            new ChartDataPoint("Transporte com nome longo", 120)
        ], 320, 240), default);

        bytes.Take(4).Should().Equal(0x89, 0x50, 0x4E, 0x47);
    }
}
