namespace ControleFinanceiro.Application.FinanceAI;

public interface IAgentFileService
{
    Task<AgentFileOutput> SalvarAsync(Guid familiaId, string nomeArquivo, string mimeType, byte[] conteudo, CancellationToken cancellationToken);
    Task<byte[]> LerAsync(string url, CancellationToken cancellationToken);

    /// <summary>Apaga os arquivos gerados antes de <paramref name="limiteUtc"/> (SEG-16). Devolve quantos saíram.</summary>
    Task<int> RemoverAnterioresAsync(DateTime limiteUtc, CancellationToken cancellationToken) => Task.FromResult(0);
}
