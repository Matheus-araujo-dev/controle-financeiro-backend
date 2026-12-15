using ControleFinanceiro.Domain.FinanceAI;
using ControleFinanceiro.SharedKernel.Abstractions;

namespace ControleFinanceiro.Application.Notificacoes;

/// <summary>Horário de envio do dia (no fuso do usuário) que está sendo atendido.</summary>
public sealed record SlotEnvio(DateOnly Data, TimeOnly Horario)
{
    public string Chave => Horario.ToString("HH:mm");
}

/// <summary>
/// Decide se, num instante, há um horário de envio vencendo para o usuário. O job roda a cada
/// poucos minutos; um horário configurado vale a partir dele até <c>tolerancia</c> depois (um
/// deploy ou atraso do job não perde o envio). A idempotência por item/dia/horário fica no
/// registro de envios, então rodar várias vezes dentro da janela não duplica nada.
/// </summary>
public static class AgendaAlertas
{
    public static readonly TimeSpan ToleranciaPadrao = TimeSpan.FromMinutes(60);

    public static DateTime ParaLocal(DateTime utc, string? fuso)
    {
        var instante = DateTime.SpecifyKind(utc, DateTimeKind.Utc);
        if (!string.IsNullOrWhiteSpace(fuso)
            && fuso != ConfiguracaoNotificacao.FusoPadrao
            && TimeZoneInfo.TryFindSystemTimeZoneById(fuso, out var zona))
        {
            return DateTime.SpecifyKind(TimeZoneInfo.ConvertTimeFromUtc(instante, zona), DateTimeKind.Unspecified);
        }

        // Padrão (ou fuso desconhecido): Brasília, com o mesmo fallback sem tzdata do resto do sistema.
        return DataReferencia.ParaBrasilia(instante);
    }

    public static SlotEnvio? SlotDevido(
        DateTime agoraUtc, string? fuso, IReadOnlyList<TimeOnly> horarios, TimeSpan tolerancia)
    {
        if (horarios.Count == 0 || tolerancia <= TimeSpan.Zero)
            return null;

        var local = ParaLocal(agoraUtc, fuso);
        var hora = TimeOnly.FromDateTime(local);
        var data = DateOnly.FromDateTime(local);

        // O horário mais recente já alcançado hoje, se ainda dentro da tolerância.
        TimeOnly? escolhido = null;
        foreach (var h in horarios.Order())
        {
            if (h <= hora && hora.ToTimeSpan() - h.ToTimeSpan() < tolerancia)
                escolhido = h;
        }

        return escolhido is null ? null : new SlotEnvio(data, escolhido.Value);
    }
}
