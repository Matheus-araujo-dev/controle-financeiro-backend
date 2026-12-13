using ControleFinanceiro.Application.FinanceAI;
using ControleFinanceiro.Infrastructure.Armazenamento;

namespace ControleFinanceiro.Infrastructure.FinanceAI;

/// <summary>
/// Arquivos gerados pelo agente no disco local (opção <c>Armazenamento:Provedor = Local</c>, para
/// desenvolvimento). Em produção o padrão é o banco (<see cref="BancoAgentFileService"/>, ARQ-02).
/// O link de download é anônimo, então o acesso depende do par exato {fileId aleatório}/{nome}.
/// </summary>
public sealed class LocalAgentFileService(string basePath) : IAgentFileService
{
    public LocalAgentFileService() : this(Path.Combine("App_Data", "agente-gerados"))
    {
    }

    public async Task<AgentFileOutput> SalvarAsync(Guid familiaId, string nomeArquivo, string mimeType, byte[] conteudo, CancellationToken cancellationToken)
    {
        var nome = NomeArquivoAgente.Higienizar(nomeArquivo);

        var fileId = Guid.NewGuid();
        var dir = Path.Combine(basePath, familiaId.ToString("D"), fileId.ToString("D"));
        Directory.CreateDirectory(dir);

        await File.WriteAllBytesAsync(Path.Combine(dir, nome), conteudo, cancellationToken);

        return new AgentFileOutput(nome, mimeType, NomeArquivoAgente.Url(fileId, nome), conteudo.Length);
    }

    public async Task<byte[]> LerAsync(string url, CancellationToken cancellationToken)
    {
        if (!NomeArquivoAgente.TentarLerUrl(url, out var fileId, out var nome) || !Directory.Exists(basePath))
        {
            throw new FileNotFoundException("Arquivo não encontrado.");
        }

        foreach (var dirFamilia in Directory.EnumerateDirectories(basePath))
        {
            var caminho = Path.Combine(dirFamilia, fileId.ToString("D"), nome);
            if (File.Exists(caminho))
                return await File.ReadAllBytesAsync(caminho, cancellationToken);
        }

        throw new FileNotFoundException("Arquivo não encontrado.");
    }

    public Task<int> RemoverAnterioresAsync(DateTime limiteUtc, CancellationToken cancellationToken)
    {
        if (!Directory.Exists(basePath))
            return Task.FromResult(0);

        var removidos = 0;
        foreach (var dirFamilia in Directory.EnumerateDirectories(basePath))
        {
            foreach (var dirArquivo in Directory.EnumerateDirectories(dirFamilia))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (Directory.GetLastWriteTimeUtc(dirArquivo) >= limiteUtc)
                    continue;

                try
                {
                    Directory.Delete(dirArquivo, recursive: true);
                    removidos++;
                }
                catch (IOException)
                {
                    // Arquivo em uso por um download: fica para a próxima limpeza.
                }
            }
        }

        return Task.FromResult(removidos);
    }
}
