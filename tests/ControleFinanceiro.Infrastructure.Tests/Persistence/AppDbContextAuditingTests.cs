using ControleFinanceiro.Domain.Cadastros.Pessoas;
using ControleFinanceiro.Domain.Identidade;
using ControleFinanceiro.Infrastructure.Persistence;
using ControleFinanceiro.SharedKernel.Abstractions;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Infrastructure.Tests.Persistence;

public sealed class AppDbContextAuditingTests
{
    private static readonly Guid Workspace = Guid.NewGuid();

    private static async Task<(AppDbContext Contexto, Microsoft.Data.Sqlite.SqliteConnection Conexao)> CriarAsync(Guid? workspace)
    {
        var connection = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;
        var context = new AppDbContext(options, new FakeClock(new DateTime(2026, 4, 3, 20, 30, 0, DateTimeKind.Utc)),
            new FakeCurrentUser("tester", workspace));
        await context.Database.EnsureCreatedAsync();
        return (context, connection);
    }

    private static Pessoa NovaPessoa(string nome = "Cliente Exemplo") =>
        Pessoa.Criar(nome, TipoPessoa.Fisica, null, null, null, null, [], true);

    [Fact]
    public async Task SaveChanges_EntidadeDeTenantSemWorkspace_DeveFalhar()
    {
        var (context, connection) = await CriarAsync(workspace: null);
        await using var _ = connection;
        await using var __ = context;

        context.Pessoas.Add(NovaPessoa());
        var gravar = () => context.SaveChangesAsync();

        await gravar.Should().ThrowAsync<InvalidOperationException>().WithMessage("*sem workspace*");
    }

    [Fact]
    public async Task SaveChanges_EntidadeDeTenantEmOutroWorkspace_DeveFalhar()
    {
        var (context, connection) = await CriarAsync(Workspace);
        await using var _ = connection;
        await using var __ = context;

        var pessoa = NovaPessoa();
        pessoa.AtribuirFamilia(Guid.NewGuid());
        context.Pessoas.Add(pessoa);
        var gravar = () => context.SaveChangesAsync();

        await gravar.Should().ThrowAsync<InvalidOperationException>().WithMessage("*workspace diferente*");
    }

    [Fact]
    public async Task SaveChanges_AoAlterar_DeveAuditarSoAsPropriedadesAlteradas()
    {
        var (context, connection) = await CriarAsync(Workspace);
        await using var _ = connection;
        await using var __ = context;
        var chave = ApiKey.Criar("Integração", "hash-secreto", "cf_abc", Workspace);
        context.ApiKeys.Add(chave);
        await context.SaveChangesAsync();

        chave.Revogar();
        await context.SaveChangesAsync();

        var criacao = await context.AuditTrailEntries.SingleAsync(e => e.Action == "Created");
        criacao.AfterJson.Should().NotContain("hash-secreto").And.NotContain("cf_abc");
        var alteracao = await context.AuditTrailEntries.SingleAsync(e => e.Action == "Updated");
        alteracao.AfterJson.Should().Contain("Ativo").And.NotContain("Nome").And.NotContain("KeyHash");
    }

    [Fact]
    public async Task SaveChanges_EntidadesDeVolume_NaoGeramAuditoria()
    {
        var (context, connection) = await CriarAsync(Workspace);
        await using var _ = connection;
        await using var __ = context;
        var usuario = Usuario.Criar("google-sub", "pessoa@example.com", "Pessoa", null);
        context.Usuarios.Add(usuario);
        context.RefreshTokens.Add(RefreshToken.Criar(usuario.Id, "hash-do-refresh", new DateTime(2026, 5, 1, 0, 0, 0, DateTimeKind.Utc)));

        await context.SaveChangesAsync();

        var trilhas = await context.AuditTrailEntries.ToListAsync();
        trilhas.Should().ContainSingle(e => e.EntityName == nameof(Usuario));
        trilhas.Should().NotContain(e => e.EntityName == nameof(RefreshToken));
        trilhas.Single().AfterJson.Should().NotContain("pessoa@example.com").And.NotContain("google-sub");
    }

    [Fact]
    public async Task SaveChangesAsync_DeveCarimbarAuditoriaECriarTrail()
    {
        await using var connection = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(connection)
            .Options;

        var clock = new FakeClock(new DateTime(2026, 4, 3, 20, 30, 0, DateTimeKind.Utc));
        var currentUser = new FakeCurrentUser("tester", Workspace);

        await using var context = new AppDbContext(options, clock, currentUser);
        await context.Database.EnsureCreatedAsync();

        var pessoa = Pessoa.Criar(
            "Cliente Exemplo",
            TipoPessoa.Fisica,
            "123.456.789-01",
            "cliente@example.com",
            "5531999998888",
            "Observacao sensivel",
            [],
            true);
        context.Pessoas.Add(pessoa);

        await context.SaveChangesAsync();

        pessoa.CreatedAtUtc.Should().Be(clock.UtcNow);
        pessoa.UpdatedAtUtc.Should().Be(clock.UtcNow);
        pessoa.CreatedBy.Should().Be("tester");
        pessoa.UpdatedBy.Should().Be("tester");

        var auditTrail = await context.AuditTrailEntries.SingleAsync();
        auditTrail.EntityName.Should().Be(nameof(Pessoa));
        auditTrail.Action.Should().Be("Created");
        auditTrail.ExecutedBy.Should().Be("tester");
        auditTrail.AfterJson.Should().Contain("[REDACTED]");
        auditTrail.AfterJson.Should().NotContain("Cliente Exemplo");
        auditTrail.AfterJson.Should().NotContain("12345678901");
        auditTrail.AfterJson.Should().NotContain("cliente@example.com");
        auditTrail.AfterJson.Should().NotContain("5531999998888");
    }

    [Fact]
    public async Task SaveChangesAsync_AoRemover_DeveRegistrarTrailDeDelete()
    {
        await using var connection = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(connection)
            .Options;

        var clock = new FakeClock(new DateTime(2026, 4, 3, 20, 30, 0, DateTimeKind.Utc));
        var currentUser = new FakeCurrentUser("tester", Workspace);

        await using var context = new AppDbContext(options, clock, currentUser);
        await context.Database.EnsureCreatedAsync();

        var pessoa = Pessoa.Criar(
            "Cliente Exemplo",
            TipoPessoa.Fisica,
            "123.456.789-01",
            "cliente@example.com",
            "5531999998888",
            "Observacao sensivel",
            [],
            true);
        context.Pessoas.Add(pessoa);
        await context.SaveChangesAsync();

        context.Pessoas.Remove(pessoa);
        await context.SaveChangesAsync();

        var deleteTrail = await context.AuditTrailEntries.SingleAsync(entry => entry.Action == "Deleted");
        deleteTrail.EntityName.Should().Be(nameof(Pessoa));
        deleteTrail.EntityId.Should().Be(pessoa.Id);
        deleteTrail.ExecutedBy.Should().Be("tester");
        deleteTrail.AfterJson.Should().BeNull();
        deleteTrail.BeforeJson.Should().NotBeNull();
        // O estado anterior é serializado com sanitização de PII.
        deleteTrail.BeforeJson.Should().Contain("[REDACTED]");
        deleteTrail.BeforeJson.Should().NotContain("Cliente Exemplo");
    }

    private sealed class FakeClock(DateTime utcNow) : IClock
    {
        public DateTime UtcNow { get; } = utcNow;
    }

    private sealed class FakeCurrentUser(string userId, Guid? workspaceId) : ICurrentUser
    {
        public bool IsAuthenticated => true;

        public string? UserId { get; } = userId;

        public string? UserEmail => null;

        public Guid? WorkspaceId { get; } = workspaceId;

        public Guid? FamiliaId => WorkspaceId;

        public string? Papel => null;
    }
}


