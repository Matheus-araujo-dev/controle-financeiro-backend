namespace ControleFinanceiro.Application.ImportacoesWhatsapp;

/// <summary>
/// Arquivo recebido numa importação do WhatsApp. O <see cref="FileStorageResult.CaminhoArquivo"/>
/// é a chave opaca gravada em <c>ImportacaoWhatsapp.CaminhoArquivo</c>: quem precisar ler ou
/// apagar o arquivo (extração, retenção) passa essa chave de volta, sem saber onde ele está (ARQ-02).
/// </summary>
public interface IFileStorage
{
    Task<FileStorageResult> SaveAsync(FileStorageRequest request, CancellationToken cancellationToken);

    /// <summary>Abre o conteúdo para leitura. Lança <see cref="FileNotFoundException"/> se não existir.</summary>
    Task<Stream> AbrirLeituraAsync(string caminhoArquivo, CancellationToken cancellationToken);

    /// <summary>Apaga o conteúdo (idempotente). Usado pela retenção dos arquivos de importação.</summary>
    Task RemoverAsync(string caminhoArquivo, CancellationToken cancellationToken);
}

public sealed record FileStorageRequest(
    Guid FamiliaId,
    Guid ImportacaoId,
    string NomeArquivo,
    string MimeType,
    string ArquivoBase64);

public sealed record FileStorageResult(string CaminhoArquivo);
