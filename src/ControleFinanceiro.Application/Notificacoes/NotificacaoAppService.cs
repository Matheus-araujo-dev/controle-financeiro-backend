using ControleFinanceiro.Application.Common.Extensions;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.Common.Validation;
using ControleFinanceiro.Contracts.Alertas;
using ControleFinanceiro.Domain.FinanceAI;
using ControleFinanceiro.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Application.Notificacoes;

/// <summary>
/// Configuração de notificações (e-mail/push) e inscrições Web Push do usuário — antes feita
/// direto no controller (ARQ-10). Os padrões vêm do domínio (<see cref="ConfiguracaoNotificacao.CriarPadrao"/>).
/// </summary>
public sealed class NotificacaoAppService(IAppDbContext db, ICurrentUser currentUser)
{
    public async Task<ConfiguracaoNotificacaoResponse> ObterConfiguracaoAsync(CancellationToken cancellationToken)
    {
        var usuarioId = currentUser.ExigirUsuarioId();
        var cfg = await db.ConfiguracoesNotificacao
            .AsNoTracking()
            .FirstOrDefaultAsync(c => c.UsuarioId == usuarioId, cancellationToken);

        // Sem configuração salva, devolve os padrões do domínio (antes repetidos no controller).
        return Projetar(cfg ?? ConfiguracaoNotificacao.CriarPadrao(currentUser.ExigirFamiliaId(), usuarioId));
    }

    /// <summary>
    /// Mesma leitura da tela para canais sem HttpContext (MCP/chat/WhatsApp), pelo usuário do contexto
    /// da ferramenta. Sem configuração salva devolve os padrões do domínio.
    /// </summary>
    public async Task<ConfiguracaoNotificacaoResponse> ObterConfiguracaoAsync(Guid familiaId, Guid usuarioId, CancellationToken cancellationToken)
    {
        var cfg = await db.ConfiguracoesNotificacao
            .AsNoTracking()
            .FirstOrDefaultAsync(c => c.UsuarioId == usuarioId, cancellationToken);
        return Projetar(cfg ?? ConfiguracaoNotificacao.CriarPadrao(familiaId, usuarioId));
    }

    public async Task<ConfiguracaoNotificacaoResponse> SalvarConfiguracaoAsync(
        SalvarConfiguracaoNotificacaoRequest request,
        CancellationToken cancellationToken)
    {
        var usuarioId = currentUser.ExigirUsuarioId();
        var cfg = await db.ConfiguracoesNotificacao
            .FirstOrDefaultAsync(c => c.UsuarioId == usuarioId, cancellationToken);

        if (cfg is null)
        {
            cfg = ConfiguracaoNotificacao.CriarPadrao(currentUser.ExigirFamiliaId(), usuarioId);
            db.ConfiguracoesNotificacao.Add(cfg);
        }

        cfg.Atualizar(
            request.EmailAtivo,
            request.EmailDestinatario,
            request.EmailVencimento,
            request.EmailDiasAntecedencia,
            request.EmailLimiteCategoria,
            request.PushAtivo,
            request.PushVencimento,
            request.PushDiasAntecedencia,
            request.PushLimiteCategoria);

        await db.SaveChangesAsync(cancellationToken);
        return Projetar(cfg);
    }

    public async Task<List<PushSubscriptionResponse>> ListarSubscriptionsAsync(CancellationToken cancellationToken)
    {
        var usuarioId = currentUser.ExigirUsuarioId();
        return await db.PushSubscriptions
            .AsNoTracking()
            .Where(s => s.UsuarioId == usuarioId && s.Ativo)
            .Select(s => new PushSubscriptionResponse(s.Id, s.Endpoint, s.Ativo))
            .ToListAsync(cancellationToken);
    }

    /// <summary>Registra a inscrição (idempotente por endpoint). Retorna <c>Criada=false</c> se já existia.</summary>
    public async Task<(PushSubscriptionResponse Inscricao, bool Criada)> RegistrarSubscriptionAsync(
        RegistrarPushSubscriptionRequest request,
        CancellationToken cancellationToken)
    {
        var usuarioId = currentUser.ExigirUsuarioId();

        // O servidor faz POST nesta URL: só https e destino público (SSRF).
        if (!DestinoExternoSeguro.UrlPermitida(request.Endpoint))
            throw ValidationExceptionFactory.Create("endpoint", "Endpoint de push inválido: informe um endereço https público.");

        var existente = await db.PushSubscriptions
            .FirstOrDefaultAsync(s => s.UsuarioId == usuarioId && s.Endpoint == request.Endpoint, cancellationToken);
        if (existente is not null)
            return (new PushSubscriptionResponse(existente.Id, existente.Endpoint, existente.Ativo), false);

        var sub = PushSubscription.Registrar(
            currentUser.ExigirFamiliaId(),
            usuarioId,
            request.Endpoint,
            request.P256dh,
            request.Auth);

        db.PushSubscriptions.Add(sub);
        await db.SaveChangesAsync(cancellationToken);
        return (new PushSubscriptionResponse(sub.Id, sub.Endpoint, sub.Ativo), true);
    }

    public async Task<bool> RemoverSubscriptionAsync(Guid id, CancellationToken cancellationToken)
    {
        var usuarioId = currentUser.ExigirUsuarioId();
        var sub = await db.PushSubscriptions
            .FirstOrDefaultAsync(s => s.Id == id && s.UsuarioId == usuarioId, cancellationToken);
        if (sub is null)
            return false;

        sub.Desativar();
        await db.SaveChangesAsync(cancellationToken);
        return true;
    }

    /// <summary>
    /// Logout: apaga a inscrição de push deste dispositivo (pelo endpoint) para o usuário, em todas
    /// as famílias dele — o navegador é o mesmo qualquer que seja o workspace. Sem o filtro de
    /// tenant de propósito; o filtro é o usuário autenticado. Idempotente: devolve quantas apagou.
    /// </summary>
    public async Task<int> RemoverSubscriptionDoDispositivoAsync(string endpoint, CancellationToken cancellationToken)
    {
        var usuarioId = currentUser.ExigirUsuarioId();
        return await db.PushSubscriptions.IgnoreQueryFilters()
            .Where(s => s.UsuarioId == usuarioId && s.Endpoint == endpoint)
            .ExecuteDeleteAsync(cancellationToken);
    }

    private static ConfiguracaoNotificacaoResponse Projetar(ConfiguracaoNotificacao c) =>
        new(c.EmailAtivo, c.EmailDestinatario, c.EmailVencimento, c.EmailDiasAntecedencia, c.EmailLimiteCategoria,
            c.PushAtivo, c.PushVencimento, c.PushDiasAntecedencia, c.PushLimiteCategoria);
}
