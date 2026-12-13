using Npgsql;

namespace ControleFinanceiro.Api.Tests.Infrastructure;

/// <summary>
/// Decide uma única vez qual banco a suíte usa e torna essa escolha visível.
/// <list type="bullet">
/// <item>PostgreSQL real quando <c>CF_TEST_POSTGRES</c> aponta para um servidor acessível (o template usa
/// <c>{DB}</c> no lugar do nome do banco).</item>
/// <item>SQLite in-memory quando a variável não existe, o servidor não responde ou <c>CF_TEST_FORCE_SQLITE=1</c>.
/// Os testes <see cref="PostgresFactAttribute"/> são pulados nesse caso.</item>
/// <item>No CI (<c>CI=true</c>, definido pelo GitHub Actions) ou com <c>CF_TEST_REQUIRE_POSTGRES=1</c>, a falta do
/// PostgreSQL é erro: a suíte não pode passar em SQLite sem ninguém perceber.</item>
/// </list>
/// </summary>
public static class TestDatabaseProvider
{
    private static readonly Lazy<string?> PostgresTemplate = new(Detectar);

    public static bool UsesPostgres => PostgresTemplate.Value is not null;

    /// <summary>Descrição do provider em uso, registrada na saída da suíte.</summary>
    public static string Descricao => UsesPostgres ? "PostgreSQL (CF_TEST_POSTGRES)" : "SQLite in-memory";

    public static string? CriarConnectionStringPostgres(string prefixo) =>
        PostgresTemplate.Value?.Replace("{DB}", $"{prefixo}_{Guid.NewGuid():N}", StringComparison.Ordinal);

    internal static bool PostgresObrigatorio(Func<string, string?> lerVariavel) =>
        string.Equals(lerVariavel("CI"), "true", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(lerVariavel("CF_TEST_REQUIRE_POSTGRES"), "1", StringComparison.Ordinal);

    /// <summary>
    /// Regra de escolha, isolada do ambiente para ser testável. Retorna o template do PostgreSQL ou null
    /// para SQLite; lança quando o PostgreSQL é obrigatório e não está disponível.
    /// </summary>
    internal static string? Escolher(Func<string, string?> lerVariavel, Func<string, Exception?> testarConexao)
    {
        var obrigatorio = PostgresObrigatorio(lerVariavel);

        if (string.Equals(lerVariavel("CF_TEST_FORCE_SQLITE"), "1", StringComparison.Ordinal))
        {
            if (obrigatorio)
            {
                throw new InvalidOperationException(
                    "CF_TEST_FORCE_SQLITE=1 não é permitido no CI: a suíte de integração precisa do PostgreSQL.");
            }

            return null;
        }

        var template = lerVariavel("CF_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(template))
        {
            return obrigatorio
                ? throw new InvalidOperationException(
                    "CF_TEST_POSTGRES não definido. No CI a suíte de integração precisa do PostgreSQL.")
                : null;
        }

        var erro = testarConexao(template.Replace("{DB}", "postgres", StringComparison.Ordinal));
        if (erro is null)
        {
            return template;
        }

        return obrigatorio
            ? throw new InvalidOperationException(
                "PostgreSQL de CF_TEST_POSTGRES indisponível. No CI a suíte não cai para SQLite.", erro)
            : null;
    }

    private static string? Detectar()
    {
        var template = Escolher(Environment.GetEnvironmentVariable, TestarConexao);
        var provider = template is null ? "SQLite in-memory" : "PostgreSQL (CF_TEST_POSTGRES)";
        Console.WriteLine($"[ControleFinanceiro.Api.Tests] Provider de banco dos testes de integração: {provider}.");
        if (template is null)
        {
            Console.WriteLine(
                "[ControleFinanceiro.Api.Tests] AVISO: SQLite não reproduz decimal em ORDER BY/SUM, ILIKE nem " +
                "transações serializáveis; os testes [PostgresFact] serão pulados. Defina CF_TEST_POSTGRES para usar PostgreSQL.");
        }

        return template;
    }

    private static Exception? TestarConexao(string connectionString)
    {
        try
        {
            using var connection = new NpgsqlConnection(connectionString);
            connection.Open();
            return null;
        }
        catch (Exception ex) when (ex is NpgsqlException or InvalidOperationException or ArgumentException or System.Net.Sockets.SocketException or TimeoutException)
        {
            return ex;
        }
    }
}
