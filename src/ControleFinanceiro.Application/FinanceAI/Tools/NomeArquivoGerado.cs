namespace ControleFinanceiro.Application.FinanceAI.Tools;

/// <summary>Nome do arquivo gerado pelas ferramentas Gerar* (CC-05): título sem caracteres inválidos + carimbo UTC.</summary>
internal static class NomeArquivoGerado
{
    public static string Criar(string titulo, string extensao) =>
        $"{Sanitizar(titulo)}-{DateTime.UtcNow:yyyyMMddHHmmss}.{extensao}";

    internal static string Sanitizar(string nome) =>
        string.Concat(nome.Where(c => !Path.GetInvalidFileNameChars().Contains(c)))
            .Replace(' ', '-')
            .ToLowerInvariant();
}
