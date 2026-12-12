using System.Text.RegularExpressions;
using ControleFinanceiro.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;

namespace ControleFinanceiro.Infrastructure.Tests.Persistence;

/// <summary>
/// INT-01: migrations rodam no boot (inclusive em banco novo ou restaurado) e não passam pela
/// auditoria. Nenhuma pode apagar lançamentos nem cadastros: limpeza de dados é script manual revisado.
/// </summary>
public sealed class MigrationsNaoApagamLancamentosTests
{
    private static readonly Regex DeleteEmTabelaProtegida = new(
        """\b(DELETE\s+FROM|TRUNCATE(\s+TABLE)?)\s+(ONLY\s+)?"?(contas_pagar|contas_receber|movimentacoes_financeiras|rateios_conta_gerencial|faturas_cartao|compras_planejadas|pessoas|contas_bancarias|cartoes|contas_gerenciais|familias|usuarios)"?(\s|;|$)""",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static IEnumerable<object[]> Migrations() =>
        typeof(AppDbContext).Assembly.GetTypes()
            .Where(t => typeof(Migration).IsAssignableFrom(t) && !t.IsAbstract)
            .OrderBy(t => t.Name)
            .Select(t => new object[] { t.Name });

    [Theory]
    [MemberData(nameof(Migrations))]
    public void Up_NaoApagaLancamentosNemCadastros(string nome)
    {
        var tipo = typeof(AppDbContext).Assembly.GetTypes().Single(t => t.Name == nome && typeof(Migration).IsAssignableFrom(t));
        var migration = (Migration)Activator.CreateInstance(tipo)!;

        var violacoes = migration.UpOperations
            .OfType<SqlOperation>()
            .Select(op => op.Sql)
            .Where(sql => DeleteEmTabelaProtegida.IsMatch(sql))
            .ToList();

        violacoes.Should().BeEmpty($"a migration {nome} não pode apagar lançamentos ou cadastros");
    }

    [Fact]
    public void Regra_DetectaDeleteEmContasPagar()
    {
        DeleteEmTabelaProtegida.IsMatch("DELETE FROM contas_pagar WHERE 1=1").Should().BeTrue();
        DeleteEmTabelaProtegida.IsMatch("delete from \"contas_receber\" c").Should().BeTrue();
        DeleteEmTabelaProtegida.IsMatch("DELETE FROM \"AlertasDigitaisEnviados\" a").Should().BeFalse();
    }
}
