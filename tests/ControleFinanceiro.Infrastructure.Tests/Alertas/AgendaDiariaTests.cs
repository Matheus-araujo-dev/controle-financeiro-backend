using ControleFinanceiro.Infrastructure.Alertas;
using FluentAssertions;

namespace ControleFinanceiro.Infrastructure.Tests.Alertas;

/// <summary>LOG-23: horário dos jobs de alerta em Brasília e execução na subida se o horário já passou.</summary>
public sealed class AgendaDiariaTests
{
    private static readonly TimeOnly Oito = new(8, 0);

    [Fact]
    public void HorarioEmBrasilia_NaoNoFusoDoServidor()
    {
        // 10:00 UTC = 07:00 em Brasília: a execução das 8h é daqui a 1 hora.
        var espera = AgendaDiaria.Espera(new DateTime(2026, 12, 10, 10, 0, 0, DateTimeKind.Utc), Oito, naSubida: false);

        espera.Should().Be(TimeSpan.FromHours(1));
    }

    [Fact]
    public void NaSubidaDepoisDoHorario_ExecutaImediatamente()
    {
        // 11:10 UTC = 08:10 em Brasília (deploy depois do horário): não pula o dia.
        AgendaDiaria.Espera(new DateTime(2026, 12, 10, 11, 10, 0, DateTimeKind.Utc), Oito, naSubida: true)
            .Should().Be(TimeSpan.Zero);
    }

    [Fact]
    public void DepoisDeExecutar_AgendaParaODiaSeguinte()
    {
        AgendaDiaria.Espera(new DateTime(2026, 12, 10, 11, 10, 0, DateTimeKind.Utc), Oito, naSubida: false)
            .Should().Be(TimeSpan.FromHours(23) + TimeSpan.FromMinutes(50));
    }
}
