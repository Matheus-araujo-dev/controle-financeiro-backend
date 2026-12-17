using ControleFinanceiro.Application.Common.Exceptions;
using ControleFinanceiro.Application.Common.Extensions;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Contracts.Alertas;
using ControleFinanceiro.Domain.FinanceAI;
using ControleFinanceiro.Domain.Financeiro;
using ControleFinanceiro.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Application.Notificacoes;

/// <summary>
/// Alertas configuráveis: preferências por tipo (canais, antecedências), horários de envio e fuso,
/// alertas vigentes da tela inicial (com dispensa) e a marca "avisar" das recorrências.
/// As variantes com (familiaId, usuarioId) atendem o MCP/agente, que não tem requisição HTTP.
/// </summary>
public sealed class PreferenciasAlertaAppService(
    IAppDbContext db,
    ICurrentUser currentUser,
    AlertasCalculador calculador,
    IClock clock)
{
    public const string CanalTela = "Tela";

    public Task<PreferenciasAlertaResponse> ObterAsync(CancellationToken ct) =>
        ObterAsync(currentUser.ExigirFamiliaId(), currentUser.ExigirUsuarioId(), ct);

    public async Task<PreferenciasAlertaResponse> ObterAsync(Guid familiaId, Guid usuarioId, CancellationToken ct)
    {
        var cfg = await db.ConfiguracoesNotificacao.AsNoTracking()
            .FirstOrDefaultAsync(c => c.UsuarioId == usuarioId && c.FamiliaId == familiaId, ct);
        var (prefs, personalizado) = await CarregarPreferenciasAsync(familiaId, usuarioId, cfg, ct);
        return Projetar(cfg, prefs, personalizado);
    }

    public Task<PreferenciasAlertaResponse> SalvarAsync(SalvarPreferenciasAlertaRequest request, CancellationToken ct) =>
        SalvarAsync(currentUser.ExigirFamiliaId(), currentUser.ExigirUsuarioId(), request, ct);

    public async Task<PreferenciasAlertaResponse> SalvarAsync(
        Guid familiaId, Guid usuarioId, SalvarPreferenciasAlertaRequest request, CancellationToken ct)
    {
        var erros = Validar(request);
        if (erros.Count > 0)
            throw new ApplicationValidationException("Um ou mais campos são inválidos.", erros);

        var cfg = await db.ConfiguracoesNotificacao
            .FirstOrDefaultAsync(c => c.UsuarioId == usuarioId && c.FamiliaId == familiaId, ct);
        var legadoAntes = cfg;
        if (cfg is null)
        {
            cfg = ConfiguracaoNotificacao.CriarPadrao(familiaId, usuarioId);
            db.ConfiguracoesNotificacao.Add(cfg);
        }

        cfg.DefinirAgenda(request.HorariosEnvio, request.FusoHorario, request.EmailDestinatario);

        var existentes = await db.PreferenciasAlerta
            .Where(p => p.UsuarioId == usuarioId && p.FamiliaId == familiaId)
            .ToListAsync(ct);

        // Tipos ausentes do pedido mantêm o valor atual (salvo ou derivado da configuração antiga).
        var atuais = PreferenciasAlertaPadrao.Completar(existentes.Select(p => p.ParaValor()), legadoAntes);
        var pedidos = request.Tipos.ToDictionary(t => TipoAlerta.Obter(t.Tipo)!.Codigo, StringComparer.Ordinal);
        foreach (var atual in atuais)
        {
            var valor = pedidos.TryGetValue(atual.Tipo, out var t)
                ? new PreferenciaAlertaValor(atual.Tipo, t.Ativo, t.Push, t.Email, t.Tela, t.AntecedenciasDias ?? atual.AntecedenciasDias)
                : atual;
            var existente = existentes.FirstOrDefault(p => p.Tipo == atual.Tipo);
            if (existente is null)
                db.PreferenciasAlerta.Add(PreferenciaAlerta.Criar(familiaId, usuarioId, valor));
            else
                existente.Atualizar(valor);
        }

        await db.SaveChangesAsync(ct);
        return await ObterAsync(familiaId, usuarioId, ct);
    }

    internal static Dictionary<string, string[]> Validar(SalvarPreferenciasAlertaRequest request)
    {
        var erros = new Dictionary<string, string[]>();
        try
        {
            ConfiguracaoNotificacao.FormatarHorarios(request.HorariosEnvio);
        }
        catch (ArgumentException ex)
        {
            erros["horariosEnvio"] = [SemParametro(ex)];
        }

        if (!string.IsNullOrWhiteSpace(request.FusoHorario) && !ConfiguracaoNotificacao.FusoValido(request.FusoHorario.Trim()))
            erros["fusoHorario"] = [$"Fuso horário desconhecido: {request.FusoHorario}."];

        var vistos = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < (request.Tipos?.Count ?? 0); i++)
        {
            var tipo = request.Tipos![i];
            var definicao = TipoAlerta.Obter(tipo.Tipo);
            if (definicao is null)
            {
                erros[$"tipos[{i}].tipo"] = [$"Tipo de alerta desconhecido: {tipo.Tipo}."];
                continue;
            }

            if (!vistos.Add(definicao.Codigo))
                erros[$"tipos[{i}].tipo"] = [$"Tipo de alerta repetido: {definicao.Nome}."];

            if (tipo.Ativo && !tipo.Push && !tipo.Email && !tipo.Tela)
                erros[$"tipos[{i}].canais"] = [$"{definicao.Nome}: escolha pelo menos um canal ou desative o alerta."];

            if (definicao.UsaAntecedencia && tipo.AntecedenciasDias is not null)
            {
                try
                {
                    var formatado = PreferenciaAlerta.FormatarAntecedencias(tipo.AntecedenciasDias);
                    if (tipo.Ativo && formatado.Length == 0)
                        erros[$"tipos[{i}].antecedenciasDias"] = [$"{definicao.Nome}: informe pelo menos uma antecedência."];
                }
                catch (ArgumentException ex)
                {
                    erros[$"tipos[{i}].antecedenciasDias"] = [$"{definicao.Nome}: {SemParametro(ex)}"];
                }
            }
        }

        if (request.Tipos is not null && request.Tipos.Any(t => t.Email) && string.IsNullOrWhiteSpace(request.EmailDestinatario))
            erros["emailDestinatario"] = ["Informe o e-mail de destino para usar o canal e-mail."];
        else if (!string.IsNullOrWhiteSpace(request.EmailDestinatario) && !request.EmailDestinatario.Contains('@'))
            erros["emailDestinatario"] = ["E-mail de destino inválido."];

        return erros;
    }

    private static string SemParametro(ArgumentException ex) =>
        ex.ParamName is null ? ex.Message : ex.Message.Replace($" (Parameter '{ex.ParamName}')", string.Empty, StringComparison.Ordinal);

    // ── Tela inicial ─────────────────────────────────────────────────────────

    public Task<IReadOnlyList<AlertaAtivoResponse>> ListarAtivosAsync(CancellationToken ct) =>
        ListarAtivosAsync(currentUser.ExigirFamiliaId(), currentUser.ExigirUsuarioId(), somenteTela: true, ct);

    /// <summary>
    /// Alertas vigentes hoje. <paramref name="somenteTela"/>: só os tipos com o canal "tela inicial"
    /// e sem os dispensados (a tela); falso: todos os tipos ativos (consulta pelo MCP).
    /// </summary>
    public async Task<IReadOnlyList<AlertaAtivoResponse>> ListarAtivosAsync(
        Guid familiaId, Guid usuarioId, bool somenteTela, CancellationToken ct)
    {
        var cfg = await db.ConfiguracoesNotificacao.AsNoTracking()
            .FirstOrDefaultAsync(c => c.UsuarioId == usuarioId && c.FamiliaId == familiaId, ct);
        var (prefs, _) = await CarregarPreferenciasAsync(familiaId, usuarioId, cfg, ct);
        if (somenteTela)
            prefs = prefs.Where(p => p.Tela).ToList();

        var hoje = DateOnly.FromDateTime(AgendaAlertas.ParaLocal(clock.UtcNow, cfg?.FusoHorario));
        var alertas = await calculador.CalcularAsync(familiaId, hoje, prefs, ct);

        if (somenteTela && alertas.Count > 0)
        {
            var chaves = alertas.Select(a => a.Chave).ToList();
            var dispensados = (await db.AlertasDigitaisEnviados.AsNoTracking()
                    .Where(a => a.UsuarioId == usuarioId && a.Canal == CanalTela && chaves.Contains(a.ChaveReferencia))
                    .Select(a => a.TipoAlerta + "|" + a.ChaveReferencia)
                    .ToListAsync(ct))
                .ToHashSet(StringComparer.Ordinal);
            alertas = alertas.Where(a => !dispensados.Contains(a.Tipo + "|" + a.Chave)).ToList();
        }

        return alertas
            .Select(a => new AlertaAtivoResponse(a.Tipo, a.Chave, a.Titulo, a.Mensagem, a.Data, a.Valor, a.Severidade, a.Link))
            .ToList();
    }

    /// <summary>Dispensa um alerta da tela inicial (para este usuário). Idempotente.</summary>
    public Task DispensarAsync(DispensarAlertaRequest request, CancellationToken ct) =>
        DispensarAsync(currentUser.ExigirUsuarioId(), request, ct);

    /// <summary>Dispensa um alerta da tela inicial (mesma regra da tela; MCP usa o usuário do contexto).</summary>
    public async Task DispensarAsync(Guid usuarioId, DispensarAlertaRequest request, CancellationToken ct)
    {
        var definicao = TipoAlerta.Obter(request.Tipo)
            ?? throw ValidationExceptionFactory("tipo", $"Tipo de alerta desconhecido: {request.Tipo}.");
        var chave = request.Chave.Trim();
        if (chave.Length == 0)
            throw ValidationExceptionFactory("chave", "Informe o alerta a dispensar.");

        var jaDispensado = await db.AlertasDigitaisEnviados.AnyAsync(
            a => a.UsuarioId == usuarioId && a.Canal == CanalTela && a.TipoAlerta == definicao.Codigo && a.ChaveReferencia == chave, ct);
        if (jaDispensado)
            return;

        var hoje = DataReferencia.Hoje(clock);
        var registro = AlertaDigitalEnviado.Registrar(usuarioId, CanalTela, definicao.Codigo, chave, hoje);
        db.AlertasDigitaisEnviados.Add(registro);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // Dispensa concorrente (duplo clique): o índice único já garantiu o registro.
            db.AlertasDigitaisEnviados.Entry(registro).State = EntityState.Detached;
        }
    }

    // ── Recorrências importantes ─────────────────────────────────────────────

    public async Task<IReadOnlyList<RecorrenciaAvisoResponse>> ListarRecorrenciasAsync(CancellationToken ct)
    {
        var familiaId = currentUser.ExigirFamiliaId();
        var regras = await db.RegrasRecorrencia.AsNoTracking()
            .Where(r => r.FamiliaId == familiaId && !r.Encerrada)
            .Select(r => new { r.Id, r.TemplateJson, r.TipoLancamento, r.Ativa, r.Avisar })
            .ToListAsync(ct);
        return regras
            .Select(r => new RecorrenciaAvisoResponse(
                r.Id,
                AlertasCalculador.DescricaoRecorrencia(r.TemplateJson) ?? "(sem descrição)",
                r.TipoLancamento == TipoLancamentoRecorrencia.ContaPagar ? "Pagar" : "Receber",
                r.Ativa,
                r.Avisar))
            .OrderByDescending(r => r.Avisar)
            .ThenBy(r => r.Descricao, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    /// <summary>A marca é da recorrência (vale para a família): Visualizador e chave de leitura não alteram.</summary>
    public Task<bool> DefinirAvisoRecorrenciaAsync(Guid recorrenciaId, bool avisar, CancellationToken ct)
    {
        if (string.Equals(currentUser.Papel, "Visualizador", StringComparison.OrdinalIgnoreCase)
            || (currentUser.AutenticadoPorApiKey && !Domain.Identidade.EscopoApiKey.PermiteEscrita(currentUser.EscopoApiKey)))
            throw new ForbiddenException("Seu acesso a esta família é somente leitura.");
        return DefinirAvisoRecorrenciaAsync(currentUser.ExigirFamiliaId(), recorrenciaId, avisar, ct);
    }

    public async Task<bool> DefinirAvisoRecorrenciaAsync(Guid familiaId, Guid recorrenciaId, bool avisar, CancellationToken ct)
    {
        var regra = await db.RegrasRecorrencia.FirstOrDefaultAsync(r => r.Id == recorrenciaId && r.FamiliaId == familiaId, ct);
        if (regra is null)
            return false;
        regra.DefinirAviso(avisar);
        await db.SaveChangesAsync(ct);
        return true;
    }

    // ── Apoio ────────────────────────────────────────────────────────────────

    internal async Task<(IReadOnlyList<PreferenciaAlertaValor> Prefs, bool Personalizado)> CarregarPreferenciasAsync(
        Guid familiaId, Guid usuarioId, ConfiguracaoNotificacao? cfg, CancellationToken ct)
    {
        var salvas = await db.PreferenciasAlerta.AsNoTracking()
            .Where(p => p.UsuarioId == usuarioId && p.FamiliaId == familiaId)
            .ToListAsync(ct);
        return (PreferenciasAlertaPadrao.Completar(salvas.Select(p => p.ParaValor()), cfg), salvas.Count > 0);
    }

    private static PreferenciasAlertaResponse Projetar(
        ConfiguracaoNotificacao? cfg, IReadOnlyList<PreferenciaAlertaValor> prefs, bool personalizado)
    {
        var horarios = cfg?.Horarios ?? ConfiguracaoNotificacao.ParseHorarios(ConfiguracaoNotificacao.HorariosPadrao);
        return new PreferenciasAlertaResponse(
            cfg?.EmailDestinatario,
            horarios.Select(h => h.ToString("HH:mm")).ToList(),
            cfg?.FusoHorario ?? ConfiguracaoNotificacao.FusoPadrao,
            personalizado,
            prefs.Select(p =>
            {
                var d = TipoAlerta.Obter(p.Tipo)!;
                return new PreferenciaTipoAlertaResponse(
                    d.Codigo, d.Nome, d.Descricao, d.UsaAntecedencia, p.Ativo, p.Push, p.Email, p.Tela, p.AntecedenciasDias);
            }).ToList());
    }

    private static ApplicationValidationException ValidationExceptionFactory(string campo, string mensagem) =>
        Common.Validation.ValidationExceptionFactory.Create(campo, mensagem);
}
