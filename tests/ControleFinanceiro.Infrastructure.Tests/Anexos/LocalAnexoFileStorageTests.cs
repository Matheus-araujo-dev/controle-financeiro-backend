using System.Security.Cryptography;
using System.Text;
using ControleFinanceiro.Infrastructure.Anexos;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.FileProviders;

namespace ControleFinanceiro.Infrastructure.Tests.Anexos;

/// <summary>TST-06: armazenamento local de anexos (limites, hash, caminho seguro e limpeza).</summary>
public sealed class LocalAnexoFileStorageTests : IDisposable
{
    private readonly DirectoryInfo _raiz = Directory.CreateTempSubdirectory("anexos-teste-");
    private readonly LocalAnexoFileStorage _storage;

    public LocalAnexoFileStorageTests()
    {
        _storage = new LocalAnexoFileStorage(new Ambiente(_raiz.FullName));
    }

    public void Dispose() => _raiz.Delete(recursive: true);

    private sealed class Ambiente(string raiz) : IWebHostEnvironment
    {
        public string WebRootPath { get; set; } = raiz;
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
        public string ApplicationName { get; set; } = "testes";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
        public string ContentRootPath { get; set; } = raiz;
        public string EnvironmentName { get; set; } = "Testing";
    }

    [Fact]
    public async Task Salvar_GravaNaPastaDaFamiliaEDoAnexoComTamanhoEHash()
    {
        var familia = Guid.NewGuid();
        var anexo = Guid.NewGuid();
        var conteudo = Encoding.UTF8.GetBytes("conteúdo do anexo");

        var resultado = await _storage.SaveAsync(familia, anexo, "boleto.pdf", new MemoryStream(conteudo), default);

        resultado.CaminhoArquivo.Should().Be($"App_Data/anexos/{familia:N}/{anexo:N}/boleto.pdf");
        resultado.TamanhoBytes.Should().Be(conteudo.Length);
        resultado.HashSha256.Should().Be(Convert.ToHexString(SHA256.HashData(conteudo)).ToLowerInvariant());

        await using var lido = await _storage.OpenReadAsync(resultado.CaminhoArquivo, default);
        using var copia = new MemoryStream();
        await lido.CopyToAsync(copia);
        copia.ToArray().Should().Equal(conteudo);
    }

    [Theory]
    [InlineData("../../../etc/passwd")]
    [InlineData("..\\..\\segredo.txt")]
    [InlineData("nota<fiscal>|?.pdf")]
    [InlineData("..")]
    public async Task Salvar_NomeMaliciosoFicaDentroDaPastaDoAnexo(string nome)
    {
        var familia = Guid.NewGuid();
        var anexo = Guid.NewGuid();

        var resultado = await _storage.SaveAsync(familia, anexo, nome, new MemoryStream([1, 2, 3]), default);

        var pastaEsperada = Path.Combine(_raiz.FullName, "App_Data", "anexos", familia.ToString("N"), anexo.ToString("N"));
        var absoluto = Path.GetFullPath(Path.Combine(_raiz.FullName, resultado.CaminhoArquivo));
        Path.GetDirectoryName(absoluto).Should().Be(pastaEsperada);
        Path.GetFileName(absoluto).Should().NotContainAny("/", "\\", "<", ">", "|", "?").And.NotBe("..");
        File.Exists(absoluto).Should().BeTrue();
    }

    [Fact]
    public async Task Salvar_ArquivoVazio_EhRecusadoSemDeixarArquivo()
    {
        var salvar = () => _storage.SaveAsync(Guid.NewGuid(), Guid.NewGuid(), "vazio.txt", new MemoryStream(), default);

        await salvar.Should().ThrowAsync<ArgumentException>();
        Directory.EnumerateFiles(_raiz.FullName, "*", SearchOption.AllDirectories).Should().BeEmpty();
    }

    [Fact]
    public async Task Salvar_AcimaDeDezMb_EhRecusadoSemDeixarArquivo()
    {
        var grande = new MemoryStream(new byte[(10 * 1024 * 1024) + 1]);

        var salvar = () => _storage.SaveAsync(Guid.NewGuid(), Guid.NewGuid(), "grande.pdf", grande, default);

        await salvar.Should().ThrowAsync<ArgumentException>().WithMessage("*10 MB*");
        Directory.EnumerateFiles(_raiz.FullName, "*", SearchOption.AllDirectories).Should().BeEmpty();
    }

    [Fact]
    public async Task Salvar_MesmoAnexoDuasVezes_NaoSobrescreve()
    {
        var familia = Guid.NewGuid();
        var anexo = Guid.NewGuid();
        await _storage.SaveAsync(familia, anexo, "a.txt", new MemoryStream([1]), default);

        var deNovo = () => _storage.SaveAsync(familia, anexo, "a.txt", new MemoryStream([2]), default);

        await deNovo.Should().ThrowAsync<IOException>();
    }

    [Theory]
    [InlineData("../fora.txt")]
    [InlineData("/etc/passwd")]
    public async Task AbrirOuExcluir_ForaDaRaiz_EhRecusado(string caminho)
    {
        var abrir = () => _storage.OpenReadAsync(caminho, default);
        var excluir = () => _storage.DeleteAsync(caminho, default);

        await abrir.Should().ThrowAsync<Exception>();
        await excluir.Should().ThrowAsync<Exception>();
    }

    [Fact]
    public async Task Abrir_ArquivoInexistente_LancaFileNotFound()
    {
        var abrir = () => _storage.OpenReadAsync("App_Data/anexos/x/y/nao-existe.pdf", default);

        await abrir.Should().ThrowAsync<FileNotFoundException>();
    }

    [Fact]
    public async Task Excluir_RemoveArquivoEAPastaVaziaDoAnexo()
    {
        var resultado = await _storage.SaveAsync(Guid.NewGuid(), Guid.NewGuid(), "a.txt", new MemoryStream([1]), default);
        var absoluto = Path.Combine(_raiz.FullName, resultado.CaminhoArquivo);

        await _storage.DeleteAsync(resultado.CaminhoArquivo, default);

        File.Exists(absoluto).Should().BeFalse();
        Directory.Exists(Path.GetDirectoryName(absoluto)).Should().BeFalse();
    }
}
