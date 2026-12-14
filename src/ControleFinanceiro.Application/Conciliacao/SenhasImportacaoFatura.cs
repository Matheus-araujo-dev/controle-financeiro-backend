using Microsoft.Extensions.Caching.Memory;

namespace ControleFinanceiro.Application.Conciliacao;

/// <summary>
/// Senha do PDF de um envio em processamento. Fica só na memória do servidor, por pouco tempo, e
/// nunca vai para o banco nem para o log: depois de um reinício o envio volta a pedir a senha.
/// </summary>
public sealed class SenhasImportacaoFatura(IMemoryCache cache)
{
    private static readonly TimeSpan Validade = TimeSpan.FromMinutes(30);

    public void Guardar(Guid importacaoId, string senha) => cache.Set(Chave(importacaoId), senha, Validade);

    public string? Ler(Guid importacaoId) => cache.TryGetValue<string>(Chave(importacaoId), out var senha) ? senha : null;

    public void Esquecer(Guid importacaoId) => cache.Remove(Chave(importacaoId));

    private static string Chave(Guid importacaoId) => "importacao-fatura:senha:" + importacaoId.ToString("N");
}
