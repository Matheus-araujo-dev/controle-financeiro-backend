using ControleFinanceiro.Application.FinanceAI;

namespace ControleFinanceiro.Infrastructure.Armazenamento;

/// <summary>
/// Arquivos gerados pelo agente (planilhas, PDF, gráficos), guardados no PostgreSQL (ARQ-02).
/// O id do arquivo no banco é o fileId do link; a limpeza diária (SEG-16) apaga os antigos.
/// </summary>
public sealed class BancoAgentFileService(ArquivosBanco arquivos) : IAgentFileService
{
    public async Task<AgentFileOutput> SalvarAsync(Guid familiaId, string nomeArquivo, string mimeType, byte[] conteudo, CancellationToken cancellationToken)
    {
        var nome = NomeArquivoAgente.Higienizar(nomeArquivo);
        var gravado = await arquivos.GravarAsync(familiaId, CategoriaArquivo.Agente, Guid.NewGuid(), nome, mimeType, conteudo, cancellationToken);
        return new AgentFileOutput(nome, mimeType, NomeArquivoAgente.Url(gravado.Id, nome), conteudo.Length);
    }

    public async Task<byte[]> LerAsync(string url, CancellationToken cancellationToken)
    {
        if (!NomeArquivoAgente.TentarLerUrl(url, out var fileId, out var nome))
            throw new FileNotFoundException("Arquivo não encontrado.");

        return await arquivos.LerArquivoAgenteAsync(fileId, nome, cancellationToken)
            ?? throw new FileNotFoundException("Arquivo não encontrado.");
    }

    public Task<int> RemoverAnterioresAsync(DateTime limiteUtc, CancellationToken cancellationToken) =>
        arquivos.RemoverAnterioresAsync(CategoriaArquivo.Agente, limiteUtc, cancellationToken);
}
