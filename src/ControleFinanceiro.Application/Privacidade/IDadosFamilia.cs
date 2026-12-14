namespace ControleFinanceiro.Application.Privacidade;

/// <summary>Linhas de uma tabela da família, prontas para serializar.</summary>
public sealed record TabelaExportada(string Nome, IReadOnlyList<IReadOnlyDictionary<string, object?>> Linhas);

/// <summary>O que o expurgo de uma família removeu.</summary>
public sealed record ExpurgoFamiliaResultado(int LinhasRemovidas, int LinhasDeAuditoriaAnonimizadas);

/// <summary>
/// Acesso aos dados de uma família inteira, dirigido pelo modelo do banco (toda tabela com
/// <c>FamiliaId</c>): tabela nova entra sozinha na exportação e no expurgo.
/// </summary>
public interface IDadosFamilia
{
    /// <summary>
    /// Dados financeiros e de cadastro da família, por tabela, sem credenciais nem conteúdo de
    /// arquivo e sem os dados pessoais de cada membro (conversas, notificações, WhatsApp).
    /// </summary>
    Task<IReadOnlyList<TabelaExportada>> LerParaExportacaoAsync(Guid familiaId, CancellationToken cancellationToken);

    /// <summary>
    /// Apaga em definitivo todas as linhas da família (inclusive arquivos, convites, chaves de API,
    /// sessões de importação e a própria família) e anonimiza a trilha de auditoria dela.
    /// </summary>
    Task<ExpurgoFamiliaResultado> ExpurgarAsync(Guid familiaId, CancellationToken cancellationToken);
}

/// <summary>Trilha de auditoria sob as regras de privacidade.</summary>
public interface IAuditoriaPrivacidade
{
    /// <summary>Registra um evento que não é alteração de entidade (ex.: exportação de dados).</summary>
    Task RegistrarEventoAsync(
        string evento, Guid entidadeId, string executadoPor, Guid? familiaId, CancellationToken cancellationToken);

    /// <summary>Troca o autor (e-mail ou id) pelo substituto em toda a trilha.</summary>
    Task<int> AnonimizarAutorAsync(
        IReadOnlyCollection<string> autores, string substituto, CancellationToken cancellationToken);

    /// <summary>Apaga o conteúdo (antes/depois) das linhas de auditoria desses registros.</summary>
    Task<int> RemoverConteudoAsync(IReadOnlyCollection<Guid> entidadeIds, CancellationToken cancellationToken);
}
