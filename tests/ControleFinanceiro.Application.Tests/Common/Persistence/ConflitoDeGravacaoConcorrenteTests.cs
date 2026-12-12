using ControleFinanceiro.Application.Common.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Application.Tests.Common.Persistence;

public sealed class ConflitoDeGravacaoConcorrenteTests
{
    /// <summary>Imita a PostgresException: o helper lê só a propriedade SqlState.</summary>
    private sealed class FakePostgresException(string sqlState) : Exception("falha do banco")
    {
        public string SqlState { get; } = sqlState;
    }

    [Theory]
    [InlineData("23505")]
    [InlineData("40P01")]
    public void Eh_ReconheceUnicidadeEDeadlock(string sqlState)
    {
        var ex = new DbUpdateException("erro ao salvar", new FakePostgresException(sqlState));

        ConflitoDeGravacaoConcorrente.Eh(ex).Should().BeTrue();
    }

    [Fact]
    public void Eh_ReconheceDeadlockEmbrulhadoPelaEstrategiaDeExecucao()
    {
        // O NpgsqlExecutionStrategy embrulha a falha transitória em InvalidOperationException.
        var ex = new InvalidOperationException("falha transitória",
            new DbUpdateException("erro ao salvar", new FakePostgresException("40P01")));

        ConflitoDeGravacaoConcorrente.Eh(ex).Should().BeTrue();
    }

    [Fact]
    public void Eh_IgnoraOutrosErros()
    {
        var ex = new DbUpdateException("erro ao salvar", new FakePostgresException("23503"));

        ConflitoDeGravacaoConcorrente.Eh(ex).Should().BeFalse();
        ConflitoDeGravacaoConcorrente.Eh(new InvalidOperationException("outra coisa")).Should().BeFalse();
    }
}
