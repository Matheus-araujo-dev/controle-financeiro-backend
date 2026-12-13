using ControleFinanceiro.Application.ImportacoesWhatsapp;
using ControleFinanceiro.Infrastructure.Anexos;
using Microsoft.AspNetCore.Hosting;

namespace ControleFinanceiro.Infrastructure.ImportacoesWhatsapp;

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
        byte[] content;

        try
        {
            content = Convert.FromBase64String(request.ArquivoBase64);
        }
        catch (FormatException exception)
        {
            throw new ArgumentException("Arquivo base64 inválido.", nameof(request.ArquivoBase64), exception);
        }

        if (content.Length > MaxFileBytes)
        {
            throw new ArgumentException("Arquivo excede o limite de 10 MB.", nameof(request.ArquivoBase64));
        }

        var sanitizedName = SanitizeFileName(request.NomeArquivo);
        var relativePath = Path.Combine("App_Data", "importacoes-whatsapp", request.ImportacaoId.ToString("N"), sanitizedName);
        var absolutePath = CaminhoArmazenamento.ResolverDentroDaRaiz(
            environment.ContentRootPath, relativePath, "Caminho de importação inválido.");

        var directory = Path.GetDirectoryName(absolutePath)
            ?? throw new InvalidOperationException("Não foi possível determinar o diretório de armazenamento.");

        Directory.CreateDirectory(directory);
        await File.WriteAllBytesAsync(absolutePath, content, cancellationToken);

        return new FileStorageResult(relativePath.Replace('\\', '/'));
    }

    public Task<int> RemoverAnterioresAsync(DateTime limiteUtc, CancellationToken cancellationToken)
    {
        var raiz = Path.Combine(environment.ContentRootPath, "App_Data", "importacoes-whatsapp");
        if (!Directory.Exists(raiz))
            return Task.FromResult(0);

        var removidos = 0;
        foreach (var dirImportacao in Directory.EnumerateDirectories(raiz))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var maisRecente = Directory.EnumerateFiles(dirImportacao, "*", SearchOption.AllDirectories)
                .Select(File.GetLastWriteTimeUtc)
                .DefaultIfEmpty(Directory.GetLastWriteTimeUtc(dirImportacao))
                .Max();
            if (maisRecente >= limiteUtc)
                continue;

            try
            {
                Directory.Delete(dirImportacao, recursive: true);
                removidos++;
            }
            catch (IOException)
            {
                // Arquivo em uso (processamento em andamento): fica para a próxima limpeza.
            }
        }

        return Task.FromResult(removidos);
    }

    // Nome vazio, "." ou ".." virava caminho de diretório e a gravação falhava com 500 (SEG-38).
    private static string SanitizeFileName(string fileName) =>
        CaminhoArmazenamento.NomeSeguro(fileName, UnsafeFileNameChars, "arquivo");
}
