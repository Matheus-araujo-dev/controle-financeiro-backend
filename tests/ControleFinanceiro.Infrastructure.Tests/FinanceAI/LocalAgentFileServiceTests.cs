using ControleFinanceiro.Infrastructure.Armazenamento;
using ControleFinanceiro.Infrastructure.FinanceAI;
using FluentAssertions;

namespace ControleFinanceiro.Infrastructure.Tests.FinanceAI;

public sealed class LocalAgentFileServiceTests : IDisposable
{
    private readonly string _base = Path.Combine(Path.GetTempPath(), "agente-" + Guid.NewGuid().ToString("N"));
    private readonly LocalAgentFileService _service;

    public LocalAgentFileServiceTests() => _service = new LocalAgentFileService(_base);

    public void Dispose()
    {
        if (Directory.Exists(_base))
            Directory.Delete(_base, recursive: true);
    }

    [Fact]
    public async Task SalvarELer_ComUrlExata_DeveDevolverConteudo()
    {
        var saida = await _service.SalvarAsync(Guid.NewGuid(), "Relatório maio.xlsx", "x", [1, 2, 3], CancellationToken.None);

        (await _service.LerAsync(saida.Url, CancellationToken.None)).Should().Equal(1, 2, 3);
        (await _service.LerAsync(Uri.UnescapeDataString(saida.Url), CancellationToken.None)).Should().Equal(1, 2, 3);
    }

    [Theory]
    [InlineData("a", "*")]
    [InlineData("a", "segredo.xlsx")]
    [InlineData("{ID}", "*")]
    [InlineData("{ID}", "*.xlsx")]
    [InlineData("{ID}", "segred?.xlsx")]
    [InlineData("{ID}", "..")]
    [InlineData("{ID}", "outro.xlsx")]
    [InlineData("{PREFIXO}", "segredo.xlsx")]
    [InlineData("00000000-0000-0000-0000-000000000000", "segredo.xlsx")]
    public async Task Ler_SemOParExatoIdENome_NaoDeveEncontrar(string fileId, string nome)
    {
        var saida = await _service.SalvarAsync(Guid.NewGuid(), "segredo.xlsx", "x", [9], CancellationToken.None);
        var id = saida.Url.Split('/')[^2];
        var url = $"/api/v1/agente/arquivos/{fileId.Replace("{ID}", id).Replace("{PREFIXO}", id[..8])}/{nome}";

        var acao = () => _service.LerAsync(url, CancellationToken.None);

        await acao.Should().ThrowAsync<FileNotFoundException>();
    }

    [Theory]
    [InlineData("../../etc/passwd", "..-..-etc-passwd")]
    [InlineData("a*b?.pdf", "a-b-.pdf")]
    [InlineData("  ", "arquivo")]
    [InlineData("..", "arquivo")]
    public void Higienizar_DeveNeutralizarCaminhosECuringas(string entrada, string esperado) =>
        NomeArquivoAgente.Higienizar(entrada).Should().Be(esperado);

    [Fact]
    public async Task Salvar_ComNomeMalicioso_NaoDeveEscreverForaDaPasta()
    {
        var saida = await _service.SalvarAsync(Guid.NewGuid(), "../../fora.txt", "x", [1], CancellationToken.None);

        saida.Nome.Should().Be("..-..-fora.txt");
        Directory.GetFiles(_base, "*", SearchOption.AllDirectories).Should().ContainSingle();
        (await _service.LerAsync(saida.Url, CancellationToken.None)).Should().Equal(1);
    }
}
