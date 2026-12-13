using ControleFinanceiro.Application.ImportacoesWhatsapp;
using ControleFinanceiro.Infrastructure.Anexos;

namespace ControleFinanceiro.Infrastructure.Armazenamento;

/// <summary>Arquivos recebidos nas importações do WhatsApp, guardados no PostgreSQL (ARQ-02).</summary>
public sealed class BancoImportFileStorage(ArquivosBanco arquivos) : IFileStorage
{
    private const int MaxFileBytes = 10 * 1024 * 1024;

    public async Task<FileStorageResult> SaveAsync(FileStorageRequest request, CancellationToken cancellationToken)
    {
        var conteudo = ArquivoImportacaoBase64.Decodificar(request.ArquivoBase64, MaxFileBytes);
        var nome = CaminhoArmazenamento.NomeSeguro(request.NomeArquivo, Path.GetInvalidFileNameChars(), "arquivo");

        var gravado = await arquivos.GravarAsync(
            request.FamiliaId, CategoriaArquivo.ImportacaoWhatsapp, request.ImportacaoId, nome, request.MimeType, conteudo, cancellationToken);
        return new FileStorageResult(ArquivosBanco.Chave(gravado.Id));
    }

    public async Task<Stream> AbrirLeituraAsync(string caminhoArquivo, CancellationToken cancellationToken)
    {
        if (!ArquivosBanco.TentarLerChave(caminhoArquivo, out var id))
            throw new FileNotFoundException("Arquivo da importação não foi encontrado.");

        return await arquivos.AbrirLeituraAsync(id, CategoriaArquivo.ImportacaoWhatsapp, cancellationToken)
            ?? throw new FileNotFoundException("Arquivo da importação não foi encontrado.");
    }

    public async Task RemoverAsync(string caminhoArquivo, CancellationToken cancellationToken)
    {
        if (ArquivosBanco.TentarLerChave(caminhoArquivo, out var id))
            await arquivos.RemoverAsync(id, CategoriaArquivo.ImportacaoWhatsapp, cancellationToken);
    }
}
