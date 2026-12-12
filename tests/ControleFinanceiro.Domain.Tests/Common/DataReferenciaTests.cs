using ControleFinanceiro.SharedKernel.Abstractions;
using FluentAssertions;

namespace ControleFinanceiro.Domain.Tests.Common;

public sealed class DataReferenciaTests
{
    [Theory]
    [InlineData("2026-12-12T01:30:00Z", "2026-12-11")]
    [InlineData("2026-12-12T02:59:59Z", "2026-12-11")]
    [InlineData("2026-12-12T03:00:00Z", "2026-12-12")]
    [InlineData("2026-12-11T23:59:00Z", "2026-12-11")]
    [InlineData("2026-07-01T02:00:00Z", "2026-06-30")]
    [InlineData("2027-01-01T02:30:00Z", "2026-12-31")]
    public void Hoje_DeveUsarFusoDeBrasilia(string instanteUtc, string esperado)
    {
        var clock = new RelogioFixo(DateTime.Parse(instanteUtc, null, System.Globalization.DateTimeStyles.AdjustToUniversal));

        DataReferencia.Hoje(clock).Should().Be(DateOnly.Parse(esperado));
    }

    [Fact]
    public void Agora_DeveDevolverHorarioDeBrasiliaSemKind()
    {
        var clock = new RelogioFixo(new DateTime(2026, 12, 12, 1, 30, 0, DateTimeKind.Utc));

        var agora = DataReferencia.Agora(clock);

        agora.Should().Be(new DateTime(2026, 12, 11, 22, 30, 0));
        agora.Kind.Should().Be(DateTimeKind.Unspecified);
    }

    [Fact]
    public void ParaBrasilia_DeveTratarInstanteSemKindComoUtc()
    {
        var semKind = new DateTime(2026, 3, 1, 2, 0, 0, DateTimeKind.Unspecified);

        DataReferencia.ParaBrasilia(semKind).Should().Be(new DateTime(2026, 2, 28, 23, 0, 0));
    }

    private sealed class RelogioFixo(DateTime utcNow) : IClock
    {
        public DateTime UtcNow => utcNow;
    }
}
