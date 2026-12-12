using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Domain.Identidade;
using ControleFinanceiro.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Application.Privacidade;

/// <summary>
/// Direito ao esquecimento (Art. 18 da LGPD). Numa única gravação: anonimiza o usuário, encerra
/// as sessões, remove as participações em famílias e os dados pessoais ligados a ele (WhatsApp,
/// push, preferências de notificação, conversas com o assistente). Família que fica sem membros
/// é desativada e tem as API keys revogadas. Único administrador de família com outros membros
/// precisa transferir a administração antes.
/// </summary>
public sealed class PrivacidadeAppService(IAppDbContext dbContext, ICurrentUser currentUser, IClock clock)
{
    public async Task SolicitarEsquecimentoAsync(CancellationToken cancellationToken)
    {
        var usuarioIdStr = currentUser.UserId
            ?? throw new UnauthorizedAccessException("Usuário não autenticado.");

        if (!Guid.TryParse(usuarioIdStr, out var usuarioId))
            throw new UnauthorizedAccessException("UserId inválido.");

        var usuario = await dbContext.Usuarios
            .SingleOrDefaultAsync(u => u.Id == usuarioId, cancellationToken)
            ?? throw new InvalidOperationException("Usuário não encontrado.");

        var participacoes = await dbContext.MembrosFamilia
            .Where(m => m.UsuarioId == usuarioId)
            .ToListAsync(cancellationToken);

        var familiasSemMembros = await ValidarSaidaDasFamiliasAsync(participacoes, cancellationToken);

        usuario.AnonimizarDados($"usuario-removido-{usuarioId:N}@anonimizado.local");

        var utcNow = clock.UtcNow;
        var tokens = await dbContext.RefreshTokens
            .Where(t => t.UsuarioId == usuarioId && t.RevogadoEmUtc == null)
            .ToListAsync(cancellationToken);
        foreach (var token in tokens)
        {
            token.Revogar(utcNow);
        }

        dbContext.MembrosFamilia.RemoveRange(participacoes);
        await EncerrarFamiliasSemMembrosAsync(familiasSemMembros, cancellationToken);
        await RemoverDadosPessoaisAsync(usuarioId, cancellationToken);

        await dbContext.SaveChangesAsync(cancellationToken);
    }

    /// <summary>
    /// Confere, antes de qualquer alteração, se o usuário pode sair de cada família e devolve as
    /// que ficarão sem membros.
    /// </summary>
    private async Task<List<Guid>> ValidarSaidaDasFamiliasAsync(
        IReadOnlyCollection<MembroFamilia> participacoes,
        CancellationToken cancellationToken)
    {
        var familiasSemMembros = new List<Guid>();

        foreach (var participacao in participacoes)
        {
            var outros = await dbContext.MembrosFamilia
                .Where(m => m.FamiliaId == participacao.FamiliaId && m.Id != participacao.Id)
                .Select(m => m.Papel)
                .ToListAsync(cancellationToken);

            if (outros.Count == 0)
            {
                familiasSemMembros.Add(participacao.FamiliaId);
                continue;
            }

            if (participacao.Papel == PapelFamilia.Administrador && !outros.Contains(PapelFamilia.Administrador))
            {
                var nome = await dbContext.Familias
                    .Where(f => f.Id == participacao.FamiliaId)
                    .Select(f => f.Nome)
                    .SingleAsync(cancellationToken);

                throw new InvalidOperationException(
                    $"Você é o único administrador da família \"{nome}\". Torne outro membro administrador antes de excluir sua conta.");
            }
        }

        return familiasSemMembros;
    }

    private async Task EncerrarFamiliasSemMembrosAsync(IReadOnlyCollection<Guid> familiasIds, CancellationToken cancellationToken)
    {
        if (familiasIds.Count == 0)
        {
            return;
        }

        var familias = await dbContext.Familias
            .Where(f => familiasIds.Contains(f.Id))
            .ToListAsync(cancellationToken);
        foreach (var familia in familias)
        {
            familia.Desativar();
        }

        var apiKeys = await dbContext.ApiKeys
            .Where(k => familiasIds.Contains(k.FamiliaId) && k.Ativo)
            .ToListAsync(cancellationToken);
        foreach (var apiKey in apiKeys)
        {
            apiKey.Revogar();
        }
    }

    /// <summary>
    /// Dados ligados ao usuário em todas as famílias (por isso sem o filtro de tenant).
    /// </summary>
    private async Task RemoverDadosPessoaisAsync(Guid usuarioId, CancellationToken cancellationToken)
    {
        dbContext.WhatsappUsuarios.RemoveRange(await dbContext.WhatsappUsuarios.IgnoreQueryFilters()
            .Where(w => w.UsuarioId == usuarioId).ToListAsync(cancellationToken));

        dbContext.WhatsappConfigAlertas.RemoveRange(await dbContext.WhatsappConfigAlertas.IgnoreQueryFilters()
            .Where(w => w.UsuarioId == usuarioId).ToListAsync(cancellationToken));

        dbContext.PushSubscriptions.RemoveRange(await dbContext.PushSubscriptions.IgnoreQueryFilters()
            .Where(p => p.UsuarioId == usuarioId).ToListAsync(cancellationToken));

        dbContext.ConfiguracoesNotificacao.RemoveRange(await dbContext.ConfiguracoesNotificacao.IgnoreQueryFilters()
            .Where(c => c.UsuarioId == usuarioId).ToListAsync(cancellationToken));

        // Mensagens e chamadas de ferramenta saem em cascata no banco.
        dbContext.AiConversas.RemoveRange(await dbContext.AiConversas.IgnoreQueryFilters()
            .Where(c => c.UsuarioId == usuarioId).ToListAsync(cancellationToken));
    }
}
