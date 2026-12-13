using FluentAssertions;
using Xunit;
using Xunit.Abstractions;

namespace ControleFinanceiro.Api.Tests.Infrastructure;

public sealed class TestDatabaseProviderTests(ITestOutputHelper output)
{
    private const string Template = "Host=localhost;Database={DB};Username=postgres;Password=x";

    private static Func<string, string?> Ambiente(params (string Nome, string Valor)[] variaveis) =>
        nome => variaveis.FirstOrDefault(v => v.Nome == nome).Valor;

    [Fact]
    public void ProviderEmUso_DeveSerInformadoNaSaida()
    {
        output.WriteLine($"Provider de banco dos testes de integração: {TestDatabaseProvider.Descricao}");
        TestDatabaseProvider.Descricao.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public void Escolher_ComPostgresAcessivel_DeveUsarOTemplateETestarNoBancoPostgres()
    {
        string? testado = null;
        var escolhido = TestDatabaseProvider.Escolher(
            Ambiente(("CF_TEST_POSTGRES", Template)),
            cs => { testado = cs; return null; });

        escolhido.Should().Be(Template);
        testado.Should().Contain("Database=postgres");
    }

    [Fact]
    public void Escolher_ForaDoCiSemPostgres_DeveCairParaSqlite()
    {
        TestDatabaseProvider.Escolher(
                Ambiente(("CF_TEST_POSTGRES", Template)),
                _ => new InvalidOperationException("recusado"))
            .Should().BeNull();
        TestDatabaseProvider.Escolher(Ambiente(), _ => null).Should().BeNull();
    }

    [Fact]
    public void Escolher_NoCiComPostgresIndisponivel_DeveFalharEmVezDeUsarSqlite()
    {
        var acao = () => TestDatabaseProvider.Escolher(
            Ambiente(("CI", "true"), ("CF_TEST_POSTGRES", Template)),
            _ => new InvalidOperationException("recusado"));

        acao.Should().Throw<InvalidOperationException>().WithMessage("*indisponível*")
            .WithInnerException<InvalidOperationException>();
    }

    [Theory]
    [InlineData("CI", "true")]
    [InlineData("CF_TEST_REQUIRE_POSTGRES", "1")]
    public void Escolher_QuandoPostgresObrigatorioSemVariavel_DeveFalhar(string nome, string valor)
    {
        var acao = () => TestDatabaseProvider.Escolher(Ambiente((nome, valor)), _ => null);

        acao.Should().Throw<InvalidOperationException>().WithMessage("*CF_TEST_POSTGRES*");
    }

    [Fact]
    public void Escolher_ForcarSqliteNoCi_DeveFalhar()
    {
        var acao = () => TestDatabaseProvider.Escolher(
            Ambiente(("CI", "true"), ("CF_TEST_FORCE_SQLITE", "1"), ("CF_TEST_POSTGRES", Template)),
            _ => null);

        acao.Should().Throw<InvalidOperationException>().WithMessage("*CF_TEST_FORCE_SQLITE*");
    }

    [Fact]
    public void Escolher_ForcarSqliteForaDoCi_DeveUsarSqlite()
    {
        TestDatabaseProvider.Escolher(
                Ambiente(("CF_TEST_FORCE_SQLITE", "1"), ("CF_TEST_POSTGRES", Template)),
                _ => null)
            .Should().BeNull();
    }
}
