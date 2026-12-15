using ControleFinanceiro.SharedKernel.Common;

namespace ControleFinanceiro.Domain.FinanceAI;

public sealed class ConfiguracaoNotificacao : TenantEntity
{
    private ConfiguracaoNotificacao() { }

    public Guid UsuarioId { get; private set; }

    public bool EmailAtivo { get; private set; }
    public string? EmailDestinatario { get; private set; }
    public bool EmailVencimento { get; private set; }
    public int EmailDiasAntecedencia { get; private set; } = 3;
    public bool EmailLimiteCategoria { get; private set; }

    public bool PushAtivo { get; private set; }
    public bool PushVencimento { get; private set; }
    public int PushDiasAntecedencia { get; private set; } = 1;
    public bool PushLimiteCategoria { get; private set; }

    public const string FusoPadrao = "America/Sao_Paulo";
    public const string HorariosPadrao = "07:00,18:00";
    public const int MaximoHorarios = 8;

    /// <summary>Horários de envio do dia (HH:mm, separados por vírgula), no fuso <see cref="FusoHorario"/>.</summary>
    public string HorariosEnvio { get; private set; } = HorariosPadrao;

    /// <summary>Fuso (IANA) em que os horários de envio são interpretados.</summary>
    public string FusoHorario { get; private set; } = FusoPadrao;

    public IReadOnlyList<TimeOnly> Horarios => ParseHorarios(HorariosEnvio);

    /// <summary>Define os horários de envio e o fuso. Lança <see cref="ArgumentException"/> se inválidos.</summary>
    public void DefinirAgenda(IEnumerable<string> horarios, string? fusoHorario, string? emailDestinatario)
    {
        HorariosEnvio = FormatarHorarios(horarios);
        var fuso = string.IsNullOrWhiteSpace(fusoHorario) ? FusoPadrao : fusoHorario.Trim();
        if (!FusoValido(fuso))
            throw new ArgumentException($"Fuso horário desconhecido: {fuso}.", nameof(fusoHorario));
        FusoHorario = fuso;
        EmailDestinatario = string.IsNullOrWhiteSpace(emailDestinatario) ? null : emailDestinatario.Trim();
    }

    public static bool FusoValido(string fuso) =>
        fuso == FusoPadrao || TimeZoneInfo.TryFindSystemTimeZoneById(fuso, out _);

    public static string FormatarHorarios(IEnumerable<string>? horarios)
    {
        var lista = new List<TimeOnly>();
        foreach (var texto in horarios ?? [])
        {
            if (!TimeOnly.TryParseExact(texto?.Trim(), "HH:mm", out var hora))
                throw new ArgumentException($"Horário inválido: \"{texto}\". Use HH:mm (ex.: 07:00).", nameof(horarios));
            lista.Add(hora);
        }

        var distintos = lista.Distinct().Order().ToList();
        if (distintos.Count == 0)
            throw new ArgumentException("Informe pelo menos um horário de envio.", nameof(horarios));
        if (distintos.Count > MaximoHorarios)
            throw new ArgumentException($"Informe no máximo {MaximoHorarios} horários de envio.", nameof(horarios));
        return string.Join(',', distintos.Select(h => h.ToString("HH:mm")));
    }

    public static IReadOnlyList<TimeOnly> ParseHorarios(string? texto) =>
        (texto ?? string.Empty)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(s => TimeOnly.TryParseExact(s, "HH:mm", out var h) ? (TimeOnly?)h : null)
            .Where(h => h is not null)
            .Select(h => h!.Value)
            .Distinct()
            .Order()
            .ToList();

    public static ConfiguracaoNotificacao CriarPadrao(Guid familiaId, Guid usuarioId)
    {
        var config = new ConfiguracaoNotificacao
        {
            Id = Guid.NewGuid(),
            UsuarioId = usuarioId,
            EmailAtivo = false,
            EmailVencimento = true,
            EmailDiasAntecedencia = 3,
            EmailLimiteCategoria = false,
            PushAtivo = false,
            PushVencimento = true,
            PushDiasAntecedencia = 1,
            PushLimiteCategoria = false,
            HorariosEnvio = HorariosPadrao,
            FusoHorario = FusoPadrao
        };
        config.AtribuirFamilia(familiaId);
        return config;
    }

    public void Atualizar(
        bool emailAtivo,
        string? emailDestinatario,
        bool emailVencimento,
        int emailDiasAntecedencia,
        bool emailLimiteCategoria,
        bool pushAtivo,
        bool pushVencimento,
        int pushDiasAntecedencia,
        bool pushLimiteCategoria)
    {
        EmailAtivo = emailAtivo;
        EmailDestinatario = string.IsNullOrWhiteSpace(emailDestinatario) ? null : emailDestinatario.Trim();
        EmailVencimento = emailVencimento;
        EmailDiasAntecedencia = Math.Clamp(emailDiasAntecedencia, 1, 30);
        EmailLimiteCategoria = emailLimiteCategoria;
        PushAtivo = pushAtivo;
        PushVencimento = pushVencimento;
        PushDiasAntecedencia = Math.Clamp(pushDiasAntecedencia, 1, 30);
        PushLimiteCategoria = pushLimiteCategoria;
    }
}
