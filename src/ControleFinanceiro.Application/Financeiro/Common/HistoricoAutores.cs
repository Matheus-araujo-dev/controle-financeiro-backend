using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Domain.Identidade;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Application.Financeiro.Common;

/// <summary>
/// Resolve o autor gravado na trilha de auditoria (ExecutedBy = e-mail do usuário ou, sem e-mail,
/// o Id do usuário/API key) para um nome legível: nome do usuário, nome da API key, ou o marcador
/// de sistema para chaves de escopo Worker (jobs automáticos como a geração de recorrências).
/// </summary>
public static class HistoricoAutores
{
    public static async Task<IReadOnlyDictionary<string, string>> ResolverAsync(
        IAppDbContext dbContext,
        IReadOnlyList<AuditEntryDto> entries,
        CancellationToken cancellationToken)
    {
        var autores = entries
            .Select(e => e.ExecutedBy?.Trim())
            .Where(a => !string.IsNullOrWhiteSpace(a) && a != HistoricoMapper.AutorSistema)
            .Select(a => a!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var nomes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (autores.Count == 0)
        {
            return nomes;
        }

        var ids = autores.Select(a => Guid.TryParse(a, out var g) ? g : Guid.Empty)
            .Where(g => g != Guid.Empty)
            .ToList();
        var emails = autores.Where(a => a.Contains('@')).Select(a => a.ToLower()).ToList();

        if (ids.Count > 0 || emails.Count > 0)
        {
            var usuarios = await dbContext.Usuarios
                .AsNoTracking()
                .Where(u => ids.Contains(u.Id) || emails.Contains(u.Email.ToLower()))
                .Select(u => new { u.Id, u.Email, u.Nome })
                .ToListAsync(cancellationToken);

            foreach (var u in usuarios)
            {
                if (string.IsNullOrWhiteSpace(u.Nome)) continue;
                nomes[u.Id.ToString()] = u.Nome;
                if (!string.IsNullOrWhiteSpace(u.Email)) nomes[u.Email] = u.Nome;
            }
        }

        var idsRestantes = ids.Where(g => !nomes.ContainsKey(g.ToString())).ToList();
        if (idsRestantes.Count > 0)
        {
            var chaves = await dbContext.ApiKeys
                .AsNoTracking()
                .IgnoreQueryFilters()
                .Where(k => idsRestantes.Contains(k.Id))
                .Select(k => new { k.Id, k.Nome, k.Escopo, k.UsuarioId })
                .ToListAsync(cancellationToken);

            // MCP/integração: a chave pode ser de um membro; o nome dele acompanha o da chave.
            var donos = chaves.Where(k => k.UsuarioId.HasValue).Select(k => k.UsuarioId!.Value).Distinct().ToList();
            var nomesDonos = donos.Count == 0
                ? new Dictionary<Guid, string>()
                : await dbContext.Usuarios.AsNoTracking()
                    .Where(u => donos.Contains(u.Id))
                    .ToDictionaryAsync(u => u.Id, u => u.Nome, cancellationToken);

            foreach (var k in chaves)
            {
                var rotulo = string.IsNullOrWhiteSpace(k.Nome) ? "Integração (API key)" : $"{k.Nome} (API key)";
                if (k.UsuarioId is { } dono && nomesDonos.TryGetValue(dono, out var nomeDono) && !string.IsNullOrWhiteSpace(nomeDono))
                {
                    rotulo = string.IsNullOrWhiteSpace(k.Nome) ? $"{nomeDono} (API key)" : $"{nomeDono} via {k.Nome} (API key)";
                }

                nomes[k.Id.ToString()] = EscopoApiKey.EhWorker(k.Escopo) ? HistoricoMapper.AutorSistema : rotulo;
            }
        }

        return nomes;
    }
}
