using System.Net;
using System.Text;
using ControleFinanceiro.Application.Common.Alertas;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.Notificacoes;
using ControleFinanceiro.Domain.FinanceAI;
using ControleFinanceiro.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ControleFinanceiro.Application.FinanceAI;

/// <summary>
/// Envio dos alertas configuráveis por push e e-mail. O job chama a cada poucos minutos; para cada
/// usuário com configuração de notificação, só envia quando um dos horários dele (no fuso dele)
/// está vencendo (<see cref="AgendaAlertas"/>). Cada item (conta, fatura, meta) é registrado em
/// <see cref="AlertaDigitalEnviado"/> por canal, dia e horário: rodar de novo na mesma janela não
/// reenvia. Limite de categoria segue a regra antiga: um aviso por faixa e competência.
/// </summary>
public sealed class AlertasEmailPushService(
    IAppDbContext db,
    IEmailAlertaService email,
    IPushAlertaService push,
    ILogger<AlertasEmailPushService> logger,
    IClock clock,
    AlertasCalculador calculador,
    IOptions<AlertasConfiguraveisOptions> opcoes)
{
    public async Task ProcessarAsync(CancellationToken cancellationToken)
    {
        var agora = clock.UtcNow;
        var tolerancia = TimeSpan.FromMinutes(Math.Max(1, opcoes.Value.ToleranciaMinutos));

        var configuracoes = await db.ConfiguracoesNotificacao.AsNoTracking().ToListAsync(cancellationToken);
        foreach (var cfg in configuracoes)
        {
            var slot = AgendaAlertas.SlotDevido(agora, cfg.FusoHorario, cfg.Horarios, tolerancia);
            if (slot is null)
                continue;

            try
            {
                await ProcessarUsuarioAsync(cfg, slot, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Falha ao processar alertas do usuário {UsuarioId}.", cfg.UsuarioId);
            }
        }
    }

    private async Task ProcessarUsuarioAsync(ConfiguracaoNotificacao cfg, SlotEnvio slot, CancellationToken ct)
    {
        var salvas = await db.PreferenciasAlerta.AsNoTracking()
            .Where(p => p.UsuarioId == cfg.UsuarioId && p.FamiliaId == cfg.FamiliaId)
            .ToListAsync(ct);
        var prefs = PreferenciasAlertaPadrao.Completar(salvas.Select(p => p.ParaValor()), cfg)
            .Where(p => p.Ativo && (p.Push || (p.Email && cfg.EmailDestinatario is not null)))
            .ToList();
        if (prefs.Count == 0)
            return;

        var alertas = await calculador.CalcularAsync(cfg.FamiliaId, slot.Data, prefs, ct);
        if (alertas.Count == 0)
            return;

        var inscricoes = prefs.Any(p => p.Push)
            ? await db.PushSubscriptions.AsNoTracking()
                .Where(s => s.UsuarioId == cfg.UsuarioId && s.FamiliaId == cfg.FamiliaId && s.Ativo)
                .ToListAsync(ct)
            : [];

        foreach (var pref in prefs)
        {
            var doTipo = alertas.Where(a => a.Tipo == pref.Tipo).ToList();
            if (doTipo.Count == 0)
                continue;
            var nomeTipo = TipoAlerta.Obter(pref.Tipo)!.Nome;

            if (pref.Email && cfg.EmailDestinatario is not null)
            {
                var novos = await FiltrarNaoEnviadosAsync(cfg.UsuarioId, AlertaDigitalEnviado.CanalEmail, pref.Tipo,
                    doTipo, a => ChaveRegistro(null, slot, a), slot, ct);
                if (novos.Count > 0)
                {
                    var assunto = novos.Count == 1 ? $"🔔 {novos[0].Titulo}" : $"🔔 {nomeTipo}: {novos.Count} aviso(s)";
                    var enviado = await email.EnviarAsync(cfg.EmailDestinatario, assunto, ConstruirHtml(nomeTipo, novos), ct);
                    if (enviado)
                        await RegistrarAsync(cfg.UsuarioId, AlertaDigitalEnviado.CanalEmail, pref.Tipo,
                            novos.Select(a => ChaveRegistro(null, slot, a)), slot.Data, ct);
                }
            }

            if (pref.Push)
            {
                foreach (var sub in inscricoes)
                {
                    var novos = await FiltrarNaoEnviadosAsync(cfg.UsuarioId, AlertaDigitalEnviado.CanalPush, pref.Tipo,
                        doTipo, a => ChaveRegistro(sub.Id, slot, a), slot, ct);
                    if (novos.Count == 0)
                        continue;

                    var (titulo, corpo) = novos.Count == 1
                        ? ($"🔔 {novos[0].Titulo}", novos[0].Mensagem)
                        : ($"🔔 {nomeTipo}", $"{novos.Count} aviso(s): " + string.Join("; ", novos.Take(3).Select(a => a.Titulo)));
                    var resultado = await push.EnviarAsync(sub, titulo, corpo, ct);
                    if (resultado == ResultadoEnvioPush.Enviado)
                        await RegistrarAsync(cfg.UsuarioId, AlertaDigitalEnviado.CanalPush, pref.Tipo,
                            novos.Select(a => ChaveRegistro(sub.Id, slot, a)), slot.Data, ct);
                    else if (resultado == ResultadoEnvioPush.InscricaoExpirada)
                        await DesativarInscricaoAsync(sub.Id, ct);
                }
            }
        }
    }

    /// <summary>
    /// Chave do registro de envio: canal (inscrição, no push) + horário + item. Limite de categoria não
    /// leva o horário: o aviso de cada faixa sai uma vez por competência.
    /// </summary>
    internal static string ChaveRegistro(Guid? inscricaoId, SlotEnvio slot, AlertaCalculado alerta)
    {
        var prefixo = inscricaoId is null ? string.Empty : $"{inscricaoId:N}|";
        return alerta.Tipo == TipoAlerta.LimiteCategoria
            ? $"{prefixo}{alerta.Chave}"
            : $"{prefixo}{slot.Chave}|{alerta.Chave}";
    }

    private async Task<List<AlertaCalculado>> FiltrarNaoEnviadosAsync(
        Guid usuarioId, string canal, string tipo, List<AlertaCalculado> alertas,
        Func<AlertaCalculado, string> chave, SlotEnvio slot, CancellationToken ct)
    {
        var chaves = alertas.Select(chave).ToList();
        var porData = tipo != TipoAlerta.LimiteCategoria;
        var enviados = (await db.AlertasDigitaisEnviados.AsNoTracking()
                .Where(a => a.UsuarioId == usuarioId && a.Canal == canal && a.TipoAlerta == tipo
                    && chaves.Contains(a.ChaveReferencia) && (!porData || a.DataEnvio == slot.Data))
                .Select(a => a.ChaveReferencia)
                .ToListAsync(ct))
            .ToHashSet(StringComparer.Ordinal);
        return alertas.Where(a => !enviados.Contains(chave(a))).ToList();
    }

    private async Task RegistrarAsync(
        Guid usuarioId, string canal, string tipo, IEnumerable<string> chaves, DateOnly data, CancellationToken ct)
    {
        foreach (var chave in chaves)
        {
            var registro = AlertaDigitalEnviado.Registrar(usuarioId, canal, tipo, chave, data);
            db.AlertasDigitaisEnviados.Add(registro);
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException ex)
            {
                // O índice único de deduplicação barrou: outra execução já registrou este alerta.
                db.AlertasDigitaisEnviados.Entry(registro).State = EntityState.Detached;
                logger.LogWarning(ex, "Alerta {Canal}/{Tipo} {Chave} já registrado por outra execução.", canal, tipo, chave);
            }
        }
    }

    private async Task DesativarInscricaoAsync(Guid inscricaoId, CancellationToken ct)
    {
        // 404/410 do serviço de push: o navegador cancelou a inscrição. Desativa para não tentar de novo.
        var inscricao = await db.PushSubscriptions.SingleOrDefaultAsync(s => s.Id == inscricaoId, ct);
        if (inscricao is not null)
        {
            inscricao.Desativar();
            await db.SaveChangesAsync(ct);
        }
    }

    internal static string ConstruirHtml(string nomeTipo, IReadOnlyList<AlertaCalculado> alertas)
    {
        var sb = new StringBuilder();
        sb.Append($"<h2>🔔 {WebUtility.HtmlEncode(nomeTipo)}</h2><ul>");
        foreach (var a in alertas)
            sb.Append($"<li><strong>{WebUtility.HtmlEncode(a.Titulo)}</strong>: {WebUtility.HtmlEncode(a.Mensagem)}</li>");
        sb.Append("</ul>");
        var total = alertas.Where(a => a.Valor is not null && a.Tipo != TipoAlerta.LimiteCategoria).Sum(a => a.Valor!.Value);
        if (total > 0)
            sb.Append($"<p><strong>Total: R$ {total:N2}</strong></p>");
        return sb.ToString();
    }
}
