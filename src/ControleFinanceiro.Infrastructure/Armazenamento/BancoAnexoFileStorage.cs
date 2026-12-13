using ControleFinanceiro.Application.Anexos;
using ControleFinanceiro.Infrastructure.Anexos;

namespace ControleFinanceiro.Infrastructure.Armazenamento;

/// <summary>Anexos guardados no PostgreSQL (ARQ-02/ARQ-07 e). A chave é <c>banco:{anexoId}</c>.</summary>
public sealed class BancoAnexoFileStorage(ArquivosBanco arquivos) : IAnexoFileStorage
{
    private const int MaxFileBytes = 10 * 1024 * 1024;

    private static readonly Dictionary<string, string> TiposPorExtensao = new(StringComparer.OrdinalIgnoreCase)
    {
        [".pdf"] = "application/pdf",
        [".jpg"] = "image/jpeg",
        [".jpeg"] = "image/jpeg",
        [".png"] = "image/png",
        [".webp"] = "image/webp",
        [".txt"] = "text/plain"
    };

    public async Task<AnexoFileStorageResult> SaveAsync(
        Guid familiaId,
        Guid anexoId,
        string nomeArquivo,
        Stream conteudo,
        CancellationToken cancellationToken)
    {
        var bytes = await LeitorLimitado.LerAsync(conteudo, MaxFileBytes, "Arquivo excede o limite de 10 MB.", cancellationToken);
        var nome = CaminhoArmazenamento.NomeSeguro(Path.GetFileName(nomeArquivo.Trim()), Path.GetInvalidFileNameChars(), "anexo");
        var tipo = TiposPorExtensao.GetValueOrDefault(Path.GetExtension(nome), "application/octet-stream");

        var gravado = await arquivos.GravarAsync(familiaId, CategoriaArquivo.Anexo, anexoId, nome, tipo, bytes, cancellationToken);
        return new AnexoFileStorageResult(ArquivosBanco.Chave(gravado.Id), gravado.TamanhoBytes, gravado.HashSha256);
    }

    public async Task<Stream> OpenReadAsync(string caminhoArquivo, CancellationToken cancellationToken)
    {
        // Caminho antigo do disco do container (perdido no deploy) ou arquivo de outra família: não encontrado.
        if (!ArquivosBanco.TentarLerChave(caminhoArquivo, out var id))
            throw new FileNotFoundException("Arquivo do anexo nao foi encontrado.");

        return await arquivos.AbrirLeituraAsync(id, CategoriaArquivo.Anexo, cancellationToken)
            ?? throw new FileNotFoundException("Arquivo do anexo nao foi encontrado.");
    }

    public async Task DeleteAsync(string caminhoArquivo, CancellationToken cancellationToken)
    {
        if (ArquivosBanco.TentarLerChave(caminhoArquivo, out var id))
            await arquivos.RemoverAsync(id, CategoriaArquivo.Anexo, cancellationToken);
    }
}
