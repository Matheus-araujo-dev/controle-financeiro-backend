namespace ControleFinanceiro.Application.ImportacoesWhatsapp;

public interface IFileStorage
{
    Task<FileStorageResult> SaveAsync(FileStorageRequest request, CancellationToken cancellationToken);

    /// <summary>Apaga os arquivos de importação gravados antes do limite (SEG-38). Devolve quantas importações.</summary>
    Task<int> RemoverAnterioresAsync(DateTime limiteUtc, CancellationToken cancellationToken);
}

public sealed record FileStorageRequest(
    Guid ImportacaoId,
    string NomeArquivo,
    string MimeType,
    string ArquivoBase64);

public sealed record FileStorageResult(string CaminhoArquivo);
