using ControleFinanceiro.SharedKernel.Abstractions;

namespace ControleFinanceiro.Api.Tests.Infrastructure;

/// <summary>
/// "Hoje" de negócio (Brasília) para montar cenários coerentes com o que a API
/// calcula, independentemente do fuso da máquina que roda os testes.
/// </summary>
internal static class DatasNegocio
{
    public static DateOnly Hoje => DateOnly.FromDateTime(DataReferencia.ParaBrasilia(DateTime.UtcNow));
}
