using ControleFinanceiro.Infrastructure.ImportacoesWhatsapp;
using FluentAssertions;
using Microsoft.Extensions.Options;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Writer;

namespace ControleFinanceiro.Infrastructure.Tests.ImportacoesWhatsapp;

public class BradescoImageReaderTests
{
    private const string Text = "Aplicativo Bradesco\nData: 25/09/2026\nSituação do Extrato: Em Aberto\n22/09 LOJA TESTE USD 0,00 R$ 0,00 R$ 100,00\n22/09 LOJA TESTE USD 0,00 R$ 0,00 R$ 100,00\n21/09 ESTORNO TESTE USD 0,00 R$ 0,00 R$ -10,00\nTotal para: PESSOA TESTE R$ 190,00";
    private static byte[] Image() => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "ImportacoesWhatsapp", "Fixtures", "bradesco-aberto-sintetico.png"));
    private static MemoryStream Pdf(int pages = 3)
    {
        var builder = new PdfDocumentBuilder();
        var png = Image();
        for (var i = 0; i < pages; i++)
            builder.AddPage(600, 800).AddPng(png, new PdfRectangle(0, -1600 + i * 800, 600, 800 + i * 800));
        return new MemoryStream(builder.Build());
    }

    [Fact]
    public async Task ImagemLongaRepetida_LeUmaVezSemPerderComprasIguais()
    {
        var engine = new FakeOcr();
        using var pdf = Pdf();
        var result = await new BradescoPdfFaturaReader(engine).ParseAsync(pdf, default, new DateOnly(2026,10,20));
        result.Itens.Select(x => x.Valor).Should().Equal(100,100,-10);
        engine.Calls.Should().Be(1);
    }

    [Fact]
    public async Task FalhaDoOcrNaoCriaLeituraParcialELiberaProximaLeitura()
    {
        var engine = new FakeOcr { Fail = true };
        using var pdf = Pdf();
        var reader = new BradescoPdfFaturaReader(engine);
        (await reader.ParseAsync(pdf, default, new DateOnly(2026,10,20))).Itens.Should().BeEmpty();
        engine.Fail = false;
        pdf.Position = 0;
        (await reader.ParseAsync(pdf, default, new DateOnly(2026,10,20))).Itens.Should().HaveCount(3);
    }

    [Fact]
    public async Task PdfAcimaDeVintePaginasNaoAcionaOcr()
    {
        using var pdf = Pdf(21);
        var engine = new FakeOcr();
        (await new BradescoPdfFaturaReader(engine).ParseAsync(pdf, default, new DateOnly(2026,10,20))).Itens.Should().BeEmpty();
        engine.Calls.Should().Be(0);
    }

    [NativeOcrFact]
    public async Task RuntimeNativoReconheceImagemSinteticaEConfereSubtotal()
    {
        var engine = new TesseractImageOcr(Options.Create(new InvoiceOcrOptions()));
        var text = await engine.ReadAsync(Image(), default);
        var result = BradescoAbertoOcrParser.Parse(text, new DateOnly(2026,10,20));
        result.Itens.Select(x => x.Valor).Should().Equal(100,100,-10);
    }

    private class FakeOcr : IInvoiceImageOcr
    {
        public int Calls { get; private set; }
        public bool Fail { get; set; }
        public Task<string> ReadAsync(byte[] png, CancellationToken cancellationToken)
        {
            Calls++;
            if (Fail) throw new InvalidOperationException();
            return Task.FromResult(Text);
        }
    }
}

/// <summary>
/// Teste do OCR real (Python + Pillow + Tesseract com o idioma "por"), o mesmo runtime que a imagem de
/// produção instala. No CI (<c>CI=true</c>) o runtime é instalado pelo passo "Install local OCR runtime" do
/// .github/workflows/ci.yml e o teste é obrigatório: se faltar algo, ele roda e falha. Fora do CI ele só é
/// pulado, com o motivo, quando o runtime não existe na máquina.
/// </summary>
public sealed class NativeOcrFactAttribute : FactAttribute
{
    public NativeOcrFactAttribute()
    {
        Skip = NativeOcrRuntime.MotivoParaPular(
            Environment.GetEnvironmentVariable("CI"),
            OperatingSystem.IsLinux(),
            NativeOcrRuntime.DiagnosticarAusencia);
    }
}

public static class NativeOcrRuntime
{
    /// <summary>Null quando o teste deve rodar; senão, o motivo exibido no relatório de testes.</summary>
    public static string? MotivoParaPular(string? ci, bool linux, Func<string?> diagnosticarAusencia)
    {
        if (string.Equals(ci, "true", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        if (!linux)
        {
            return "OCR nativo validado no CI Linux com Tesseract e Pillow instalados.";
        }

        var ausencia = diagnosticarAusencia();
        return ausencia is null
            ? null
            : $"Runtime de OCR nativo indisponível nesta máquina ({ausencia}); obrigatório no CI, que instala tesseract-ocr, tesseract-ocr-por e python3-pil.";
    }

    /// <summary>Descreve o que falta para o OCR nativo rodar, ou null se o runtime está completo.</summary>
    public static string? DiagnosticarAusencia()
    {
        var options = new InvoiceOcrOptions();
        var idiomas = Executar(options.TesseractExecutable, "--list-langs");
        if (idiomas is null)
        {
            return $"executável '{options.TesseractExecutable}' não encontrado";
        }

        if (!idiomas.Split('\n').Any(linha => linha.Trim() == "por"))
        {
            return "idioma 'por' do Tesseract não instalado";
        }

        return Executar(options.PythonExecutable, "-c \"import PIL\"") is null
            ? $"'{options.PythonExecutable}' sem o pacote Pillow (PIL)"
            : null;
    }

    private static string? Executar(string arquivo, string argumentos)
    {
        try
        {
            using var processo = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(arquivo, argumentos)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            });
            if (processo is null)
            {
                return null;
            }

            // Tesseract antigo escreve a lista de idiomas em stderr.
            var saida = processo.StandardOutput.ReadToEndAsync();
            var erro = processo.StandardError.ReadToEndAsync();
            if (!processo.WaitForExit(TimeSpan.FromSeconds(30)))
            {
                processo.Kill(entireProcessTree: true);
                return null;
            }

            return processo.ExitCode == 0 ? saida.Result + "\n" + erro.Result : null;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }
}

public class NativeOcrRuntimeTests
{
    [Fact]
    public void NoCi_NuncaPula_MesmoSemRuntime()
    {
        NativeOcrRuntime.MotivoParaPular("true", linux: true, () => "executável 'tesseract' não encontrado")
            .Should().BeNull();
    }

    [Fact]
    public void ForaDoCiComRuntimeCompleto_NaoPula()
    {
        NativeOcrRuntime.MotivoParaPular(null, linux: true, () => null).Should().BeNull();
    }

    [Fact]
    public void ForaDoCiSemRuntime_PulaInformandoOQueFalta()
    {
        NativeOcrRuntime.MotivoParaPular(null, linux: true, () => "idioma 'por' do Tesseract não instalado")
            .Should().Contain("idioma 'por'").And.Contain("obrigatório no CI");
    }

    [Fact]
    public void ForaDoLinux_Pula()
    {
        NativeOcrRuntime.MotivoParaPular(null, linux: false, () => null).Should().NotBeNull();
    }
}
