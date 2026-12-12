using ControleFinanceiro.Application.FinanceAI;

namespace ControleFinanceiro.Infrastructure.FinanceAI;

/// <summary>
/// Arquivos gerados pelo agente (planilhas/PDF). O link de download é anônimo
/// (precisa abrir no WhatsApp e em clientes MCP), então o acesso depende de
/// conhecer o par exato {fileId aleatório}/{nome}: nada de busca por padrão.
/// </summary>
public sealed class LocalAgentFileService(string basePath) : IAgentFileService
{
    private const int TamanhoMaximoNome = 150;

    public LocalAgentFileService() : this(Path.Combine("App_Data", "agente-gerados"))
    {
    }

    public async Task<AgentFileOutput> SalvarAsync(Guid familiaId, string nomeArquivo, string mimeType, byte[] conteudo, CancellationToken cancellationToken)
    {
        var nome = Higienizar(nomeArquivo);

        var fileId = Guid.NewGuid();
        var dir = Path.Combine(basePath, familiaId.ToString("D"), fileId.ToString("D"));
        Directory.CreateDirectory(dir);

        await File.WriteAllBytesAsync(Path.Combine(dir, nome), conteudo, cancellationToken);

        var url = $"/api/v1/agente/arquivos/{fileId:D}/{Uri.EscapeDataString(nome)}";
        return new AgentFileOutput(nome, mimeType, url, conteudo.Length);
    }

    public async Task<byte[]> LerAsync(string url, CancellationToken cancellationToken)
    {
        var parts = url.Split('/');
        if (parts.Length < 6
            || !Guid.TryParseExact(parts[^2], "D", out var fileId)
            || NomeSeguro(Uri.UnescapeDataString(parts[^1])) is not { } nome
            || !Directory.Exists(basePath))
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

    /// <summary>Nomes vêm de títulos escolhidos pela LLM: troca o que não é seguro em vez de falhar.</summary>
    internal static string Higienizar(string? nomeArquivo)
    {
        var invalidos = Path.GetInvalidFileNameChars();
        var limpo = new string((nomeArquivo ?? string.Empty).Trim()
            .Select(c => c is '*' or '?' or '/' or '\\' or ':' or '%' || Array.IndexOf(invalidos, c) >= 0 ? '-' : c)
            .ToArray());
        if (limpo.Length > TamanhoMaximoNome)
            limpo = limpo[^TamanhoMaximoNome..];

        return NomeSeguro(limpo) ?? "arquivo";
    }

    /// <summary>Aceita apenas um nome simples: sem diretórios, curingas ou caracteres inválidos.</summary>
    internal static string? NomeSeguro(string? nomeArquivo)
    {
        if (string.IsNullOrWhiteSpace(nomeArquivo) || nomeArquivo.Length > TamanhoMaximoNome)
            return null;

        var nome = nomeArquivo.Trim();
        if (nome is "." or ".."
            || nome != Path.GetFileName(nome)
            || nome.IndexOfAny(['*', '?', '/', '\\', ':', '\0']) >= 0
            || nome.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            return null;
        }

        return nome;
    }
}
