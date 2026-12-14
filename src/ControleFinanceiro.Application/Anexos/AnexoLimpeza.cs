using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Domain.Anexos;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ControleFinanceiro.Application.Anexos;

/// <summary>
/// Limpeza de anexos quando o dono some. O vínculo é polimórfico (sem FK para a conta), então a
/// exclusão física de uma conta precisa retirar os vínculos à mão (R2-BE-35); o anexo que ficar sem
/// nenhum vínculo sai junto, e o arquivo é apagado depois da gravação.
/// </summary>
public static class AnexoLimpeza
{
    /// <summary>
    /// Marca para remoção os vínculos das entidades informadas e os anexos que ficariam sem vínculo.
    /// Devolve os caminhos dos arquivos a apagar depois do <c>SaveChanges</c>
    /// (<see cref="ApagarArquivosAsync"/>).
    /// </summary>
    public static async Task<IReadOnlyCollection<string>> RemoverVinculosAsync(
        IAppDbContext dbContext,
        TipoEntidadeAnexo tipo,
        IReadOnlyCollection<Guid> entidadeIds,
        CancellationToken cancellationToken)
    {
        if (entidadeIds.Count == 0) return [];

        var vinculos = await dbContext.AnexoVinculos
            .Where(x => x.TipoEntidade == tipo && entidadeIds.Contains(x.EntidadeId))
            .ToListAsync(cancellationToken);
        if (vinculos.Count == 0) return [];

        dbContext.AnexoVinculos.RemoveRange(vinculos);

        var idsVinculos = vinculos.Select(x => x.Id).ToArray();
        var anexoIds = vinculos.Select(x => x.AnexoId).Distinct().ToArray();
        var anexosSemOutroVinculo = await dbContext.Anexos
            .Where(a => anexoIds.Contains(a.Id) &&
                        !dbContext.AnexoVinculos.Any(v => v.AnexoId == a.Id && !idsVinculos.Contains(v.Id)))
            .ToListAsync(cancellationToken);
        dbContext.Anexos.RemoveRange(anexosSemOutroVinculo);

        return anexosSemOutroVinculo.Select(x => x.CaminhoArquivo).ToArray();
    }

    /// <summary>
    /// Apaga os arquivos depois de o registro já ter sido removido. A falha não desfaz a exclusão:
    /// fica registrada (R2-BE-28) para a coleta de órfãos, em vez de virar erro para o usuário.
    /// </summary>
    public static async Task ApagarArquivosAsync(IAnexoFileStorage fileStorage, IReadOnlyCollection<string> caminhos, ILogger logger)
    {
        foreach (var caminho in caminhos)
        {
            try
            {
                await fileStorage.DeleteAsync(caminho, CancellationToken.None);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Anexo removido do banco, mas o arquivo {Caminho} não foi apagado (órfão).", caminho);
            }
        }
    }
}
