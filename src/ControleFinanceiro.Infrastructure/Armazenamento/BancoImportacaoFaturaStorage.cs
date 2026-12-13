using ControleFinanceiro.Application.Financeiro.Importacao;
using ControleFinanceiro.Infrastructure.Anexos;

namespace ControleFinanceiro.Infrastructure.Armazenamento;

/// <summary>Arquivos de fatura aguardando processamento, guardados no PostgreSQL (ARQ-02).</summary>
public sealed class BancoImportacaoFaturaStorage(ArquivosBanco arquivos) : IArquivoImportacaoFaturaStorage
{
    public async Task<string> SalvarAsync(Guid familiaId, Guid importacaoId, string nomeArquivo, string contentType, byte[] conteudo, CancellationToken cancellationToken)
    {
        var nome = CaminhoArmazenamento.NomeSeguro(nomeArquivo, Path.GetInvalidFileNameChars(), "fatura");
        var gravado = await arquivos.GravarAsync(familiaId, CategoriaArquivo.ImportacaoFatura, importacaoId, nome, contentType, conteudo, cancellationToken);
        return ArquivosBanco.Chave(gravado.Id);
    }

    public async Task<Stream> AbrirLeituraAsync(string chave, CancellationToken cancellationToken)
    {
        if (!ArquivosBanco.TentarLerChave(chave, out var id))
            throw new FileNotFoundException("Arquivo da importação não foi encontrado.");

        return await arquivos.AbrirLeituraAsync(id, CategoriaArquivo.ImportacaoFatura, cancellationToken)
            ?? throw new FileNotFoundException("Arquivo da importação não foi encontrado.");
    }

    public async Task RemoverAsync(string chave, CancellationToken cancellationToken)
    {
        if (ArquivosBanco.TentarLerChave(chave, out var id))
            await arquivos.RemoverAsync(id, CategoriaArquivo.ImportacaoFatura, cancellationToken);
    }
}
