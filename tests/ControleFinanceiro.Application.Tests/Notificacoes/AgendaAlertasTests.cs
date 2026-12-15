using ControleFinanceiro.Application.Notificacoes;
using FluentAssertions;

namespace ControleFinanceiro.Application.Tests.Notificacoes;

public sealed class AgendaAlertasTests
{
    private static readonly TimeOnly[] Padrao = [new(7, 0), new(18, 0)];
    private static readonly TimeSpan Tolerancia = TimeSpan.FromMinutes(60);

    // 2026-12-15 10:05 UTC = 07:05 em São Paulo (UTC-3).
    private static DateTime Utc(int hora, int minuto, int dia = 15) => new(2026, 12, dia, hora, minuto, 0, DateTimeKind.Utc);

    [Fact]
    public void DentroDaJanela_DoHorario_DevolveSlotNoDiaLocal()
    {
        var slot = AgendaAlertas.SlotDevido(Utc(10, 5), "America/Sao_Paulo", Padrao, Tolerancia);

        slot.Should().Be(new SlotEnvio(new DateOnly(2026, 12, 15), new TimeOnly(7, 0)));
        slot!.Chave.Should().Be("07:00");
    }

    [Theory]
    [InlineData(9, 59)]  // 06:59 local: antes do horário
    [InlineData(11, 0)]  // 08:00 local: passou da tolerância
    [InlineData(16, 0)]  // 13:00 local: entre horários
    public void ForaDaJanela_NaoEnvia(int hora, int minuto) =>
        AgendaAlertas.SlotDevido(Utc(hora, minuto), "America/Sao_Paulo", Padrao, Tolerancia).Should().BeNull();

    [Fact]
    public void NoLimiteDaJanela_InicioIncluiFimExclui()
    {
        AgendaAlertas.SlotDevido(Utc(10, 0), null, Padrao, Tolerancia)!.Horario.Should().Be(new TimeOnly(7, 0));
        AgendaAlertas.SlotDevido(Utc(10, 59), null, Padrao, Tolerancia).Should().NotBeNull();
        AgendaAlertas.SlotDevido(Utc(11, 0), null, Padrao, Tolerancia).Should().BeNull();
    }

    [Fact]
    public void SegundoHorario_DoDia()
    {
        var slot = AgendaAlertas.SlotDevido(Utc(21, 10), "America/Sao_Paulo", Padrao, Tolerancia);

        slot!.Horario.Should().Be(new TimeOnly(18, 0));
    }

    [Fact]
    public void HorariosProximos_EscolheOMaisRecente()
    {
        TimeOnly[] horarios = [new(7, 0), new(7, 30)];

        AgendaAlertas.SlotDevido(Utc(10, 40), null, horarios, Tolerancia)!.Horario.Should().Be(new TimeOnly(7, 30));
    }

    [Fact]
    public void Fuso_DeterminaHoraEDataLocal()
    {
        // 02:30 UTC do dia 16 = 23:30 do dia 15 em São Paulo; em UTC já é dia 16.
        TimeOnly[] noite = [new(23, 0)];
        AgendaAlertas.SlotDevido(Utc(2, 30, 16), "America/Sao_Paulo", noite, Tolerancia)
            .Should().Be(new SlotEnvio(new DateOnly(2026, 12, 15), new TimeOnly(23, 0)));

        TimeOnly[] madrugada = [new(2, 0)];
        AgendaAlertas.SlotDevido(Utc(2, 30, 16), "UTC", madrugada, Tolerancia)
            .Should().Be(new SlotEnvio(new DateOnly(2026, 12, 16), new TimeOnly(2, 0)));
        AgendaAlertas.SlotDevido(Utc(2, 30, 16), "America/Sao_Paulo", madrugada, Tolerancia).Should().BeNull();
    }

    [Fact]
    public void FusoDesconhecido_UsaBrasilia()
    {
        AgendaAlertas.ParaLocal(Utc(10, 0), "Fuso/Inexistente").Should().Be(new DateTime(2026, 12, 15, 7, 0, 0));
        AgendaAlertas.ParaLocal(Utc(10, 0), null).Hour.Should().Be(7);
    }

    [Fact]
    public void SemHorarios_OuToleranciaZero_NaoEnvia()
    {
        AgendaAlertas.SlotDevido(Utc(10, 5), null, [], Tolerancia).Should().BeNull();
        AgendaAlertas.SlotDevido(Utc(10, 5), null, Padrao, TimeSpan.Zero).Should().BeNull();
    }
}
