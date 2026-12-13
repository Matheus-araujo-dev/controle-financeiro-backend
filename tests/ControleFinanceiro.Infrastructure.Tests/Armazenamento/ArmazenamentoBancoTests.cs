using Microsoft.Extensions.Configuration;
using System.Security.Cryptography;
using ControleFinanceiro.Application.ImportacoesWhatsapp;
using ControleFinanceiro.Infrastructure.Armazenamento;
using ControleFinanceiro.Infrastructure.Persistence;
using ControleFinanceiro.SharedKernel.Abstractions;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Infrastructure.Tests.Armazenamento;

/// <summary>
/// ARQ-02: o conteúdo de anexos, importações e arquivos do agente fica no banco
/// (tabela arquivos_armazenados), isolado por família e lido em blocos.
/// </summary>
public sealed class ArmazenamentoBancoTests : IAsyncLifetime
{
    private readonly SqliteConnection _connection = new("Data Source=:memory:;Foreign Keys=False");
    private readonly RelogioFixo _relogio = new() { UtcNow = new DateTime(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc) };
    private DbContextOptions<AppDbContext> _options = null!;
    private static readonly Guid FamiliaA = Guid.NewGuid();
    private static readonly Guid FamiliaB = Guid.NewGuid();

    public async Task InitializeAsync()
    {
        await _connection.OpenAsync();
        _options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).Options;
        await using var db = new AppDbContext(_options);
        await db.Database.EnsureCreatedAsync();
    }

    public async Task DisposeAsync() => await _connection.DisposeAsync();

    private AppDbContext Contexto(Guid? workspace)
    {
        var db = new AppDbContext(_options, _relogio);
        if (workspace is { } w) db.DefinirWorkspaceCorrente(w);
        return db;
    }

    private ArquivosBanco Arquivos(AppDbContext db, int tamanhoBloco = ArquivosBanco.TamanhoBlocoPadrao) =>
        new(db, _relogio, tamanhoBloco);

    private static byte[] Bytes(int tamanho)
    {
        var bytes = new byte[tamanho];
        Random.Shared.NextBytes(bytes);
        return bytes;
    }

    private static async Task<byte[]> LerTudoAsync(Stream stream)
    {
        await using (stream)
        {
            using var memoria = new MemoryStream();
            await stream.CopyToAsync(memoria);
            return memoria.ToArray();
        }
    }

    [Fact]
    public async Task Anexo_SalvarELer_DevolveOMesmoConteudoComHashETamanho()
    {
        var conteudo = Bytes(3000);
        var anexoId = Guid.NewGuid();
        await using var db = Contexto(FamiliaA);
        var storage = new BancoAnexoFileStorage(Arquivos(db));

        var resultado = await storage.SaveAsync(FamiliaA, anexoId, "boleto.pdf", new MemoryStream(conteudo), CancellationToken.None);

        resultado.CaminhoArquivo.Should().Be($"banco:{anexoId:N}");
        resultado.TamanhoBytes.Should().Be(3000);
        resultado.HashSha256.Should().Be(Convert.ToHexString(SHA256.HashData(conteudo)).ToLowerInvariant());
        (await LerTudoAsync(await storage.OpenReadAsync(resultado.CaminhoArquivo, CancellationToken.None))).Should().Equal(conteudo);

        var linha = await db.Set<ArquivoArmazenado>().AsNoTracking().SingleAsync();
        linha.FamiliaId.Should().Be(FamiliaA);
        linha.Categoria.Should().Be(CategoriaArquivo.Anexo);
        linha.NomeArquivo.Should().Be("boleto.pdf");
        linha.CreatedAtUtc.Should().Be(_relogio.UtcNow);
    }

    [Fact]
    public async Task Anexo_DeOutraFamilia_NaoEhServido()
    {
        string caminho;
        await using (var dbA = Contexto(FamiliaA))
        {
            caminho = (await new BancoAnexoFileStorage(Arquivos(dbA))
                .SaveAsync(FamiliaA, Guid.NewGuid(), "a.pdf", new MemoryStream(Bytes(10)), CancellationToken.None)).CaminhoArquivo;
        }

        await using var dbB = Contexto(FamiliaB);
        var acao = () => new BancoAnexoFileStorage(Arquivos(dbB)).OpenReadAsync(caminho, CancellationToken.None);
        await acao.Should().ThrowAsync<FileNotFoundException>();

        await using var semWorkspace = Contexto(null);
        var semFamilia = () => new BancoAnexoFileStorage(Arquivos(semWorkspace)).OpenReadAsync(caminho, CancellationToken.None);
        await semFamilia.Should().ThrowAsync<FileNotFoundException>();
    }

    [Fact]
    public async Task Anexo_ExcluirDeOutraFamilia_NaoApagaEDaPropriaApaga()
    {
        await using var dbA = Contexto(FamiliaA);
        var storageA = new BancoAnexoFileStorage(Arquivos(dbA));
        var caminho = (await storageA.SaveAsync(FamiliaA, Guid.NewGuid(), "a.pdf", new MemoryStream(Bytes(10)), CancellationToken.None)).CaminhoArquivo;

        await using (var dbB = Contexto(FamiliaB))
            await new BancoAnexoFileStorage(Arquivos(dbB)).DeleteAsync(caminho, CancellationToken.None);
        (await dbA.Set<ArquivoArmazenado>().CountAsync()).Should().Be(1);

        await storageA.DeleteAsync(caminho, CancellationToken.None);
        (await dbA.Set<ArquivoArmazenado>().IgnoreQueryFilters().CountAsync()).Should().Be(0);
    }

    [Theory]
    [InlineData("App_Data/anexos/abc/def/boleto.pdf")]
    [InlineData("banco:nao-e-guid")]
    [InlineData("")]
    public async Task Anexo_CaminhoLegadoOuInvalido_DaArquivoNaoEncontrado(string caminho)
    {
        await using var db = Contexto(FamiliaA);
        var storage = new BancoAnexoFileStorage(Arquivos(db));

        var acao = () => storage.OpenReadAsync(caminho, CancellationToken.None);

        await acao.Should().ThrowAsync<FileNotFoundException>();
        await storage.DeleteAsync(caminho, CancellationToken.None);
    }

    [Fact]
    public async Task Anexo_AcimaDoLimite_RecusaSemGravar()
    {
        await using var db = Contexto(FamiliaA);
        var storage = new BancoAnexoFileStorage(Arquivos(db));

        var acao = () => storage.SaveAsync(FamiliaA, Guid.NewGuid(), "g.pdf", new MemoryStream(new byte[10 * 1024 * 1024 + 1]), CancellationToken.None);

        await acao.Should().ThrowAsync<ArgumentException>();
        (await db.Set<ArquivoArmazenado>().CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task Leitura_EmBlocos_PermiteSeekELeituraParcial()
    {
        var conteudo = Bytes(10_000);
        await using var db = Contexto(FamiliaA);
        var arquivos = Arquivos(db, tamanhoBloco: 1024);
        var gravado = await arquivos.GravarAsync(FamiliaA, CategoriaArquivo.Anexo, Guid.NewGuid(), "x.bin", "application/octet-stream", conteudo, CancellationToken.None);

        await using var stream = (await arquivos.AbrirLeituraAsync(gravado.Id, CategoriaArquivo.Anexo, CancellationToken.None))!;
        stream.CanSeek.Should().BeTrue();
        stream.Length.Should().Be(10_000);

        stream.Seek(9_000, SeekOrigin.Begin);
        var fim = new byte[2_000];
        var lidos = await stream.ReadAsync(fim);
        lidos.Should().BeLessThanOrEqualTo(1_000);
        var total = lidos;
        while (total < 1_000)
            total += await stream.ReadAsync(fim.AsMemory(total));
        fim[..1_000].Should().Equal(conteudo[9_000..]);
        (await stream.ReadAsync(fim)).Should().Be(0);

        stream.Position = 0;
        var sincrono = new byte[10_000];
        var lidoSincrono = 0;
        while (lidoSincrono < sincrono.Length)
            lidoSincrono += stream.Read(sincrono, lidoSincrono, sincrono.Length - lidoSincrono);
        sincrono.Should().Equal(conteudo);
    }

    [Fact]
    public async Task Importacao_SalvarLerERemover_IsoladoPorFamilia()
    {
        var conteudo = Bytes(500);
        var importacaoId = Guid.NewGuid();
        await using var dbA = Contexto(FamiliaA);
        var storageA = new BancoImportFileStorage(Arquivos(dbA));

        var resultado = await storageA.SaveAsync(
            new FileStorageRequest(FamiliaA, importacaoId, "../fatura.pdf", "application/pdf", Convert.ToBase64String(conteudo)),
            CancellationToken.None);

        resultado.CaminhoArquivo.Should().Be($"banco:{importacaoId:N}");
        (await LerTudoAsync(await storageA.AbrirLeituraAsync(resultado.CaminhoArquivo, CancellationToken.None))).Should().Equal(conteudo);
        (await dbA.Set<ArquivoArmazenado>().SingleAsync()).Categoria.Should().Be(CategoriaArquivo.ImportacaoWhatsapp);

        await using (var dbB = Contexto(FamiliaB))
        {
            var outraFamilia = () => new BancoImportFileStorage(Arquivos(dbB)).AbrirLeituraAsync(resultado.CaminhoArquivo, CancellationToken.None);
            await outraFamilia.Should().ThrowAsync<FileNotFoundException>();
        }

        await storageA.RemoverAsync(resultado.CaminhoArquivo, CancellationToken.None);
        (await dbA.Set<ArquivoArmazenado>().IgnoreQueryFilters().CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task Importacao_RemoverPorRotinaSemWorkspace_ApagaPeloCaminhoGravado()
    {
        string caminho;
        await using (var dbA = Contexto(FamiliaA))
        {
            caminho = (await new BancoImportFileStorage(Arquivos(dbA)).SaveAsync(
                new FileStorageRequest(FamiliaA, Guid.NewGuid(), "a.txt", "text/plain", Convert.ToBase64String([1, 2])),
                CancellationToken.None)).CaminhoArquivo;
        }

        await using var rotina = Contexto(null);
        await new BancoImportFileStorage(Arquivos(rotina)).RemoverAsync(caminho, CancellationToken.None);

        (await rotina.Set<ArquivoArmazenado>().IgnoreQueryFilters().CountAsync()).Should().Be(0);
    }

    [Theory]
    [InlineData("@@@nao-e-base64@@@")]
    [InlineData("")]
    public async Task Importacao_Base64InvalidoOuVazio_LancaArgumentException(string base64)
    {
        await using var db = Contexto(FamiliaA);
        var acao = () => new BancoImportFileStorage(Arquivos(db)).SaveAsync(
            new FileStorageRequest(FamiliaA, Guid.NewGuid(), "x.pdf", "application/pdf", base64), CancellationToken.None);

        await acao.Should().ThrowAsync<ArgumentException>();
    }

    [Fact]
    public async Task Importacao_AcimaDe10MB_LancaArgumentException()
    {
        await using var db = Contexto(FamiliaA);
        var acao = () => new BancoImportFileStorage(Arquivos(db)).SaveAsync(
            new FileStorageRequest(FamiliaA, Guid.NewGuid(), "x.pdf", "application/pdf", Convert.ToBase64String(new byte[10 * 1024 * 1024 + 1])),
            CancellationToken.None);

        await acao.Should().ThrowAsync<ArgumentException>();
    }

    [Fact]
    public async Task Agente_SalvarELer_PeloParExatoIdENome_SemDependerDaFamiliaCorrente()
    {
        await using var dbA = Contexto(FamiliaA);
        var saida = await new BancoAgentFileService(Arquivos(dbA)).SalvarAsync(FamiliaA, "Relatório maio.xlsx", "x", [1, 2, 3], CancellationToken.None);

        // O link é anônimo (WhatsApp/MCP): a leitura não tem workspace.
        await using var anonimo = Contexto(null);
        var servico = new BancoAgentFileService(Arquivos(anonimo));
        (await servico.LerAsync(saida.Url, CancellationToken.None)).Should().Equal(1, 2, 3);
        (await servico.LerAsync(Uri.UnescapeDataString(saida.Url), CancellationToken.None)).Should().Equal(1, 2, 3);
        saida.Nome.Should().Be("Relatório maio.xlsx");
    }

    [Theory]
    [InlineData("a", "segredo.xlsx")]
    [InlineData("{ID}", "*")]
    [InlineData("{ID}", "outro.xlsx")]
    [InlineData("{ID}", "..")]
    [InlineData("{PREFIXO}", "segredo.xlsx")]
    [InlineData("00000000-0000-0000-0000-000000000000", "segredo.xlsx")]
    public async Task Agente_SemOParExatoIdENome_NaoEncontra(string fileId, string nome)
    {
        await using var db = Contexto(FamiliaA);
        var servico = new BancoAgentFileService(Arquivos(db));
        var saida = await servico.SalvarAsync(FamiliaA, "segredo.xlsx", "x", [9], CancellationToken.None);
        var id = saida.Url.Split('/')[^2];
        var url = $"/api/v1/agente/arquivos/{fileId.Replace("{ID}", id).Replace("{PREFIXO}", id[..8])}/{nome}";

        var acao = () => servico.LerAsync(url, CancellationToken.None);

        await acao.Should().ThrowAsync<FileNotFoundException>();
    }

    [Fact]
    public async Task Agente_ArquivoDeAnexoComMesmoId_NaoEhServidoPeloLinkDoAgente()
    {
        await using var db = Contexto(FamiliaA);
        var anexoId = Guid.NewGuid();
        await new BancoAnexoFileStorage(Arquivos(db)).SaveAsync(FamiliaA, anexoId, "boleto.pdf", new MemoryStream([1]), CancellationToken.None);

        var acao = () => new BancoAgentFileService(Arquivos(db)).LerAsync($"/api/v1/agente/arquivos/{anexoId:D}/boleto.pdf", CancellationToken.None);

        await acao.Should().ThrowAsync<FileNotFoundException>();
    }

    [Fact]
    public async Task Agente_RemoverAnteriores_ApagaSoArquivosDoAgenteVencidos()
    {
        await using var db = Contexto(FamiliaA);
        var arquivos = Arquivos(db);
        var servico = new BancoAgentFileService(arquivos);
        var antigo = await servico.SalvarAsync(FamiliaA, "antigo.pdf", "application/pdf", [1], CancellationToken.None);
        await new BancoAnexoFileStorage(arquivos).SaveAsync(FamiliaA, Guid.NewGuid(), "anexo.pdf", new MemoryStream([1]), CancellationToken.None);
        _relogio.UtcNow = _relogio.UtcNow.AddDays(8);
        var novo = await servico.SalvarAsync(FamiliaB, "novo.pdf", "application/pdf", [2], CancellationToken.None);

        await using var rotina = Contexto(null);
        var removidos = await new BancoAgentFileService(Arquivos(rotina)).RemoverAnterioresAsync(_relogio.UtcNow.AddDays(-7), CancellationToken.None);

        removidos.Should().Be(1);
        var restantes = await rotina.Set<ArquivoArmazenado>().IgnoreQueryFilters().Select(a => a.NomeArquivo).ToListAsync();
        restantes.Should().BeEquivalentTo("anexo.pdf", "novo.pdf");
        var lerAntigo = () => servico.LerAsync(antigo.Url, CancellationToken.None);
        await lerAntigo.Should().ThrowAsync<FileNotFoundException>();
        (await servico.LerAsync(novo.Url, CancellationToken.None)).Should().Equal(2);
    }

    [Theory]
    [InlineData("../../etc/passwd", "..-..-etc-passwd")]
    [InlineData("a*b?.pdf", "a-b-.pdf")]
    [InlineData("  ", "arquivo")]
    [InlineData("..", "arquivo")]
    public void NomeArquivoAgente_Higienizar_NeutralizaCaminhosECuringas(string entrada, string esperado) =>
        NomeArquivoAgente.Higienizar(entrada).Should().Be(esperado);

    private sealed class RelogioFixo : IClock
    {
        public DateTime UtcNow { get; set; }
    }
}

public sealed class ArmazenamentoConfiguracaoTests
{
    [Theory]
    [InlineData(null, typeof(BancoAnexoFileStorage), typeof(BancoImportFileStorage), typeof(BancoAgentFileService))]
    [InlineData("Banco", typeof(BancoAnexoFileStorage), typeof(BancoImportFileStorage), typeof(BancoAgentFileService))]
    [InlineData("local", typeof(ControleFinanceiro.Infrastructure.Anexos.LocalAnexoFileStorage),
        typeof(ControleFinanceiro.Infrastructure.ImportacoesWhatsapp.LocalImportFileStorage),
        typeof(ControleFinanceiro.Infrastructure.FinanceAI.LocalAgentFileService))]
    public void Provedor_PadraoEhBanco_ELocalSoPorConfiguracao(string? provedor, Type anexos, Type importacoes, Type agente)
    {
        var configuracao = new Microsoft.Extensions.Configuration.ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Armazenamento:Provedor"] = provedor })
            .Build();
        var services = new Microsoft.Extensions.DependencyInjection.ServiceCollection();

        DependencyInjection.AdicionarArmazenamentoDeArquivos(services, configuracao);

        services.Single(s => s.ServiceType == typeof(ControleFinanceiro.Application.Anexos.IAnexoFileStorage)).ImplementationType.Should().Be(anexos);
        services.Single(s => s.ServiceType == typeof(IFileStorage)).ImplementationType.Should().Be(importacoes);
        services.Single(s => s.ServiceType == typeof(ControleFinanceiro.Application.FinanceAI.IAgentFileService)).ImplementationType.Should().Be(agente);
    }
}
