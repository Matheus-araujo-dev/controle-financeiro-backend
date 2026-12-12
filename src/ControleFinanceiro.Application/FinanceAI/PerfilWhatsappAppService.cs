using ControleFinanceiro.Application.Common.Extensions;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.Common.Validation;
using ControleFinanceiro.Contracts.Agente;
using ControleFinanceiro.Domain.FinanceAI;
using ControleFinanceiro.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Application.FinanceAI;

/// <summary>
/// Vínculo do WhatsApp e preferências de alerta do usuário — antes feitos direto no controller
/// (ARQ-10). O vínculo continua passando pela verificação por código (<see cref="IWhatsappVinculoService"/>).
/// </summary>
public sealed class PerfilWhatsappAppService(
    IAppDbContext db,
    ICurrentUser currentUser,
    IWhatsappVinculoService vinculo)
{
    public async Task<WhatsappPerfilResponse> ObterStatusAsync(CancellationToken cancellationToken)
    {
        var usuarioId = currentUser.ExigirUsuarioId();
        var wup = await db.WhatsappUsuarios
            .AsNoTracking()
            .FirstOrDefaultAsync(w => w.UsuarioId == usuarioId, cancellationToken);

        return wup is null ? new WhatsappPerfilResponse(null, false, null) : Projetar(wup);
    }

    public async Task<WhatsappPerfilResponse> RegistrarAsync(WhatsappRegistrarRequest request, CancellationToken cancellationToken)
    {
        var usuarioId = currentUser.ExigirUsuarioId();
        var telefone = WhatsappUsuario.NormalizarTelefone(request.Telefone);
        if (string.IsNullOrEmpty(telefone) || telefone.Length < 10)
            throw ValidationExceptionFactory.Create("telefone", "Número de telefone inválido.");

        // O número só fica ativo depois que o dono devolve, pelo próprio WhatsApp, o
        // código enviado a ele (SEG-04).
        var wup = await vinculo.SolicitarAsync(
            currentUser.ExigirFamiliaId(), usuarioId, telefone, currentUser.UserEmail, cancellationToken);

        return Projetar(wup);
    }

    public async Task DesativarAsync(CancellationToken cancellationToken)
    {
        var usuarioId = currentUser.ExigirUsuarioId();
        var wup = await db.WhatsappUsuarios
            .FirstOrDefaultAsync(w => w.UsuarioId == usuarioId, cancellationToken);

        if (wup is not null)
        {
            wup.Desativar();
            await db.SaveChangesAsync(cancellationToken);
        }
    }

    public async Task<WhatsappAlertasResponse> ObterAlertasAsync(CancellationToken cancellationToken)
    {
        var usuarioId = currentUser.ExigirUsuarioId();
        var cfg = await db.WhatsappConfigAlertas
            .AsNoTracking()
            .FirstOrDefaultAsync(c => c.UsuarioId == usuarioId, cancellationToken);

        // Sem configuração salva, devolve os padrões do domínio (antes repetidos no controller).
        return Projetar(cfg ?? WhatsappConfigAlerta.CriarPadrao(currentUser.ExigirFamiliaId(), usuarioId));
    }

    public async Task<WhatsappAlertasResponse> AtualizarAlertasAsync(WhatsappAlertasRequest request, CancellationToken cancellationToken)
    {
        var usuarioId = currentUser.ExigirUsuarioId();
        var cfg = await db.WhatsappConfigAlertas
            .FirstOrDefaultAsync(c => c.UsuarioId == usuarioId, cancellationToken);

        if (cfg is null)
        {
            cfg = WhatsappConfigAlerta.CriarPadrao(currentUser.ExigirFamiliaId(), usuarioId);
            db.WhatsappConfigAlertas.Add(cfg);
        }

        cfg.Atualizar(
            request.ReceberVencimento,
            request.DiasAntecedenciaVencimento,
            request.ReceberLimiteCategoria,
            request.ReceberLimiteResponsavel);

        await db.SaveChangesAsync(cancellationToken);
        return Projetar(cfg);
    }

    private static WhatsappPerfilResponse Projetar(WhatsappUsuario wup) =>
        new(wup.Telefone, wup.Ativo, wup.VerificadoEm, wup.VerificacaoPendente);

    private static WhatsappAlertasResponse Projetar(WhatsappConfigAlerta cfg) =>
        new(cfg.ReceberVencimento, cfg.DiasAntecedenciaVencimento, cfg.ReceberLimiteCategoria, cfg.ReceberLimiteResponsavel);
}
