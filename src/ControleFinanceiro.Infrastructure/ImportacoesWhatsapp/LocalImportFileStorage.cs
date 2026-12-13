using ControleFinanceiro.Application.ImportacoesWhatsapp;
using ControleFinanceiro.Infrastructure.Anexos;
using ControleFinanceiro.Infrastructure.Armazenamento;
using Microsoft.AspNetCore.Hosting;

namespace ControleFinanceiro.Infrastructure.ImportacoesWhatsapp;

/// <summary>
/// Arquivos de importação no disco local (opção <c>Armazenamento:Provedor = Local</c>, para
/// desenvolvimento). Em produção o padrão é o banco (<see cref="BancoImportFileStorage"/>, ARQ-02).
/// </summary>
public sealed class LocalImportFileStorage(IWebHostEnvironment environment) : IFileStorage
{
    private const int MaxFileBytes = 10 * 1024 * 1024;
    private static readonly char[] UnsafeFileNameChars =
        Path.GetInvalidFileNameChars()
            .Concat(['<', '>', ':', '"', '/', '\\', '|', '?', '*'])
            .Distinct()
            .ToArray();

    public async Task<FileStorageResult> SaveAsync(FileStorageRequest request, CancellationToken cancellationToken)
    {
        var content = ArquivoImportacaoBase64.Decodificar(request.ArquivoBase64, MaxFileBytes);

        var sanitizedName = SanitizeFileName(request.NomeArquivo);
        var relativePath = Path.Combine("App_Data", "importacoes-whatsapp", request.ImportacaoId.ToString("N"), sanitizedName);
        var absolutePath = ResolverCaminho(relativePath);

        var directory = Path.GetDirectoryName(absolutePath)
            ?? throw new InvalidOperationException("Não foi possível determinar o diretório de armazenamento.");

        Directory.CreateDirectory(directory);
        await File.WriteAllBytesAsync(absolutePath, content, cancellationToken);

        return new FileStorageResult(relativePath.Replace('\\', '/'));
    }

    public Task<Stream> AbrirLeituraAsync(string caminhoArquivo, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var absolutePath = ResolverCaminho(caminhoArquivo);
        if (!File.Exists(absolutePath)) throw new FileNotFoundException("Arquivo da importação não foi encontrado.");
        return Task.FromResult<Stream>(new FileStream(absolutePath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, true));
    }

    public Task RemoverAsync(string caminhoArquivo, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var absolutePath = ResolverCaminho(caminhoArquivo);
        if (File.Exists(absolutePath)) File.Delete(absolutePath);

        var directory = Path.GetDirectoryName(absolutePath);
        if (directory is not null && Directory.Exists(directory) && !Directory.EnumerateFileSystemEntries(directory).Any())
            Directory.Delete(directory);
        return Task.CompletedTask;
    }

    // Só lê e grava dentro da raiz da aplicação, mesmo que o caminho venha absoluto (SEG-38).
    private string ResolverCaminho(string caminho) =>
        CaminhoArmazenamento.ResolverDentroDaRaiz(environment.ContentRootPath, caminho, "Caminho de importação inválido.");

    // Nome vazio, "." ou ".." virava caminho de diretório e a gravação falhava com 500 (SEG-38).
    private static string SanitizeFileName(string fileName) =>
        CaminhoArmazenamento.NomeSeguro(fileName, UnsafeFileNameChars, "arquivo");
}
