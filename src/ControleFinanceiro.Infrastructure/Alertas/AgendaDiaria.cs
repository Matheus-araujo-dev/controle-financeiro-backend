using ControleFinanceiro.SharedKernel.Abstractions;

namespace ControleFinanceiro.Infrastructure.Alertas;

/// <summary>
/// Agenda dos jobs diários de alerta (LOG-23). O horário configurado é de Brasília, não do fuso do
/// container (UTC). Na subida, se o horário do dia já passou, executa logo: um deploy depois do horário
/// não pula o dia. Executar de novo no mesmo dia é seguro porque cada alerta é deduplicado no banco
/// (índice único de alertas enviados), inclusive entre instâncias.
/// </summary>
public static class AgendaDiaria
{
    public static TimeSpan Espera(DateTime agoraUtc, TimeOnly horario, bool naSubida)
    {
        var agora = DataReferencia.ParaBrasilia(agoraUtc);
        var candidato = agora.Date.Add(horario.ToTimeSpan());
        if (candidato > agora)
            return candidato - agora;
        return naSubida ? TimeSpan.Zero : candidato.AddDays(1) - agora;
    }
}
