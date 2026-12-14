namespace ControleFinanceiro.Application.Financeiro.Importacao;

/// <summary>
/// Arquivo de fatura guardado enquanto a importação é processada em segundo plano. A chave devolvida
/// é opaca; o conteúdo sobrevive a reinícios do servidor e é apagado quando a importação termina.
/// </summary>
public interface IArquivoImportacaoFaturaStorage
{
    Task<string> SalvarAsync(Guid familiaId, Guid importacaoId, string nomeArquivo, string contentType, byte[] conteudo, CancellationToken cancellationToken);

    /// <summary>Lança <see cref="FileNotFoundException"/> se o arquivo não existir neste workspace.</summary>
    Task<Stream> AbrirLeituraAsync(string chave, CancellationToken cancellationToken);

    Task RemoverAsync(string chave, CancellationToken cancellationToken);
}
