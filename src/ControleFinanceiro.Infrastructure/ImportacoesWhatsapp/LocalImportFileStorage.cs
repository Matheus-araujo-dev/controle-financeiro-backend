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

    // Provisório até o PR #280 (armazenamento no banco), que substitui esta classe e traz a mesma assinatura.
    public Task RemoverAsync(string caminhoArquivo, CancellationToken cancellationToken)
    {
        var absolutePath = CaminhoArmazenamento.ResolverDentroDaRaiz(
            environment.ContentRootPath, caminhoArquivo, "Caminho de importação inválido.");
        if (File.Exists(absolutePath))
            File.Delete(absolutePath);
        return Task.CompletedTask;
    }

    // Nome vazio, "." ou ".." virava caminho de diretório e a gravação falhava com 500 (SEG-38).
    private static string SanitizeFileName(string fileName) =>
        CaminhoArmazenamento.NomeSeguro(fileName, UnsafeFileNameChars, "arquivo");
}
