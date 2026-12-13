using ControleFinanceiro.Application.ImportacoesWhatsapp;
using FluentAssertions;

namespace ControleFinanceiro.Application.Tests.ImportacoesWhatsapp;

/// <summary>UX-W-23: nome e tipo do documento baixado vêm do WhatsApp e não são confiáveis.</summary>
public sealed class DocumentoImportacaoWhatsappTests
{
    [Theory]
    [InlineData("fatura.pdf", "fatura.pdf")]
    [InlineData("../../etc/passwd", "passwd")]
    [InlineData("C:\\temp\\nota.pdf", "nota.pdf")]
    [InlineData("fatura \"marco\".pdf", "fatura _marco_.pdf")]
    [InlineData("linha\r\nquebrada.pdf", "linha__quebrada.pdf")]
    [InlineData("  ", "documento")]
    [InlineData(null, "documento")]
    [InlineData("..", "documento")]
    public void NomeSeguro_RemoveCaminhoECaracteresPerigosos(string? original, string esperado)
    {
        DocumentoImportacaoWhatsappResult.NomeSeguro(original).Should().Be(esperado);
    }

    [Fact]
    public void NomeSeguro_LimitaOTamanhoPreservandoAExtensao()
    {
        var nome = DocumentoImportacaoWhatsappResult.NomeSeguro(new string('a', 400) + ".pdf");

        nome.Length.Should().Be(DocumentoImportacaoWhatsappResult.TamanhoMaximoNome);
        nome.Should().EndWith(".pdf");
    }

    [Theory]
    [InlineData("application/pdf", "application/pdf")]
    [InlineData("IMAGE/JPEG", "image/jpeg")]
    [InlineData("image/png; charset=binary", "image/png")]
    [InlineData("text/html", "application/octet-stream")]
    [InlineData("image/svg+xml", "application/octet-stream")]
    [InlineData("application/javascript", "application/octet-stream")]
    [InlineData(null, "application/octet-stream")]
    public void TipoSeguro_SoDeixaPassarTiposConhecidos(string? mimeType, string esperado)
    {
        DocumentoImportacaoWhatsappResult.TipoSeguro(mimeType).Should().Be(esperado);
    }
}
