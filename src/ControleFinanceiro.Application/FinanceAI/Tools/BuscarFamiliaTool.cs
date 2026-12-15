using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.FinanceAI.Agente;
using ControleFinanceiro.Domain.Identidade;
using ControleFinanceiro.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Application.FinanceAI.Tools;

/// <summary>
/// Família/espaço atual e membros (tela Espaços), somente leitura. Convites pendentes
/// aparecem sem token. API keys e configuração da LLM ficam fora do agente de propósito:
/// a API proíbe autenticação por API key nesses recursos (uma chave roubada não lista
/// nem gerencia outras chaves nem a configuração da LLM), então expô-los aqui furaria
/// essa regra — ver docs/AGENTE_IA_E_MCP.md.
/// A família vem do contexto da ferramenta (chat/WhatsApp/MCP), não do HttpContext:
/// nos canais sem requisição HTTP o ICurrentUser não tem workspace associado.
/// </summary>
public sealed class BuscarFamiliaTool(IAppDbContext db, IClock clock) : IFinanceTool
{
    public string Name => "buscar_familia";
    public string Description => "Mostra a família/espaço atual, meu papel, os membros (nome, e-mail e papel) e convites pendentes, como a tela de Espaços. Somente leitura: convidar, remover membro e mudar papel é na tela.";
    public string InputSchema => """{"type":"object","properties":{},"required":[]}""";

    public async Task<string> ExecuteAsync(string inputJson, ToolContext context, CancellationToken cancellationToken)
    {
        var familia = await db.Familias.AsNoTracking()
            .SingleOrDefaultAsync(f => f.Id == context.FamiliaId, cancellationToken);
        if (familia is null)
            return RespostaFerramenta.NaoEncontrado("familia", "Família não encontrada para esta credencial.");

        var membros = await db.MembrosFamilia.AsNoTracking()
            .Where(m => m.FamiliaId == context.FamiliaId)
            .Include(m => m.Usuario)
            .OrderBy(m => m.CreatedAtUtc)
            .Select(m => new
            {
                id = m.Id,
                nome = m.Usuario!.Nome,
                email = m.Usuario!.Email,
                papel = m.Papel.ToString()
            })
            .ToListAsync(cancellationToken);

        var utcNow = clock.UtcNow;
        var convitesPendentes = await db.ConvitesFamilia.AsNoTracking()
            .Where(c => c.FamiliaId == context.FamiliaId
                && c.Status == StatusConviteFamilia.Pendente
                && c.ExpiraEmUtc > utcNow)
            .OrderBy(c => c.CreatedAtUtc)
            .Select(c => new
            {
                id = c.Id,
                emailConvidado = c.EmailConvidado,
                papel = c.Papel.ToString(),
                status = c.Status.ToString(),
                expiraEmUtc = c.ExpiraEmUtc
            })
            .ToListAsync(cancellationToken);

        return AgenteJson.Serializar(new
        {
            id = familia.Id,
            nome = familia.Nome,
            meuPapel = context.Papel.ToString(),
            membros,
            convitesPendentes
        });
    }
}
