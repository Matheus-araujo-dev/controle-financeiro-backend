using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Domain.Identidade;
using ControleFinanceiro.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Application.FinanceAI.Agente;

/// <summary>
/// Papel com que o agente executa ferramentas — o mesmo no chat, no WhatsApp e no MCP
/// (SEG-14: uma API key "Administrador" era admin no MCP e Membro no chat).
/// </summary>
public interface IPapelAgente
{
    Task<PapelFamilia> ResolverAsync(Guid familiaId, Guid usuarioId, CancellationToken cancellationToken);
}

public sealed class PapelAgente(IAppDbContext db, ICurrentUser currentUser) : IPapelAgente
{
    public async Task<PapelFamilia> ResolverAsync(Guid familiaId, Guid usuarioId, CancellationToken cancellationToken)
    {
        // R2-BE-34: chave sem escopo de escrita opera como Visualizador — o executor recusa toda
        // ferramenta que não seja de leitura, no MCP e no chat. O escopo é teto: vale mesmo
        // quando a chave pertence a um administrador.
        if (currentUser.AutenticadoPorApiKey && !EscopoApiKey.PermiteEscrita(currentUser.EscopoApiKey))
            return PapelFamilia.Visualizador;

        if (usuarioId != Guid.Empty)
        {
            var papelMembro = await db.MembrosFamilia.AsNoTracking()
                .Where(m => m.FamiliaId == familiaId && m.UsuarioId == usuarioId)
                .Select(m => (PapelFamilia?)m.Papel)
                .FirstOrDefaultAsync(cancellationToken);

            if (papelMembro is { } papel)
                return papel;
        }

        return PapelDaCredencial(currentUser.Papel);
    }

    /// <summary>
    /// Papel de quem não é membro (API key): o papel gravado na chave, e o
    /// padrão "Agente" opera como Membro (lança e consulta, sem ações de administrador).
    /// </summary>
    public static PapelFamilia PapelDaCredencial(string? papel) =>
        Enum.TryParse<PapelFamilia>(papel, ignoreCase: true, out var valor) && Enum.IsDefined(valor)
            ? valor
            : PapelFamilia.Membro;
}
