using ControleFinanceiro.Application.FinanceAI;
using ControleFinanceiro.Domain.FinanceAI;
using ControleFinanceiro.Infrastructure.Persistence;
using ControleFinanceiro.SharedKernel.Abstractions;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace ControleFinanceiro.Api.Tests.FinanceAI;

/// <summary>
/// Testa o LlmEffectiveOptionsResolver (banco prevalece sobre o appsettings)
/// contra um AppDbContext real em SQLite em memória.
/// </summary>
public sealed class LlmEffectiveOptionsResolverTests
{
    private sealed class UsuarioTeste(Guid? familiaId) : ICurrentUser
    {
        public bool IsAuthenticated => familiaId is not null;

        public string? UserId => "usuario-teste";

        public string? UserEmail => "teste@teste.local";

        public Guid? WorkspaceId => familiaId;

        public Guid? FamiliaId => familiaId;

        public string? Papel => "Administrador";
    }

    private sealed class RelogioFixo(DateTime utcNow) : IClock
    {
        public DateTime UtcNow { get; set; } = utcNow;
    }

    /// <summary>Protetor falso: "prot:" + chave; Unprotect devolve null para valores fora do formato.</summary>
    private sealed class ProtetorFalso : ILlmApiKeyProtector
    {
        public string Protect(string chave) => "prot:" + chave;

        public string? Unprotect(string? valorProtegido) =>
            valorProtegido is not null && valorProtegido.StartsWith("prot:", StringComparison.Ordinal)
                ? valorProtegido["prot:".Length..]
                : null;
    }

    private sealed class BancoTeste : IAsyncDisposable
    {
        private readonly SqliteConnection _connection;

        public AppDbContext Db { get; }

        public Guid FamiliaId { get; }

        private readonly ICurrentUser _usuario;

        public LlmOptions Appsettings { get; } = new()
        {
            Provider = "Anthropic",
            BaseUrl = string.Empty,
            FastModel = "haiku-appsettings",
            ReasoningModel = "sonnet-appsettings",
            MaxTokens = 1024,
            Enabled = true,
            ApiKey = "appsettings-key"
        };

        private BancoTeste(SqliteConnection connection, AppDbContext db, Guid familiaId, ICurrentUser usuario)
        {
            _connection = connection;
            Db = db;
            FamiliaId = familiaId;
            _usuario = usuario;
        }

        public static async Task<BancoTeste> CriarAsync(ICurrentUser? usuario = null)
        {
            var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync();
            usuario ??= new UsuarioTeste(Guid.NewGuid());
            var familia = usuario.FamiliaId ?? Guid.NewGuid();
            var options = new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite(connection)
                .Options;
            var db = new AppDbContext(options, new RelogioFixo(DateTime.UtcNow), usuario);
            await db.Database.EnsureCreatedAsync();
            return new BancoTeste(connection, db, familia, usuario);
        }

        public LlmEffectiveOptionsResolver CriarResolver(ICurrentUser? usuario = null) =>
            new(
                Db,
                usuario ?? _usuario,
                Options.Create(Appsettings),
                new ProtetorFalso(),
                NullLogger<LlmEffectiveOptionsResolver>.Instance);

        public async ValueTask DisposeAsync()
        {
            await Db.DisposeAsync();
            await _connection.DisposeAsync();
        }
    }

    [Fact]
    public async Task ResolverAsync_SemConfiguracao_DeveRetornarAppsettings()
    {
        await using var banco = await BancoTeste.CriarAsync();
        var resolver = banco.CriarResolver();

        var opts = await resolver.ResolverAsync(CancellationToken.None);

        opts.Provider.Should().Be("Anthropic");
        opts.FastModel.Should().Be("haiku-appsettings");
        opts.ReasoningModel.Should().Be("sonnet-appsettings");
        opts.MaxTokens.Should().Be(1024);
        opts.Enabled.Should().BeTrue();
        opts.ApiKey.Should().Be("appsettings-key");
    }

    [Fact]
    public async Task ResolverAsync_ComConfiguracaoNoBanco_DevePrevalecerComChaveDescriptografada()
    {
        await using var banco = await BancoTeste.CriarAsync();
        banco.Db.ConfiguracoesLlm.Add(ConfiguracaoLlm.Criar(
            banco.FamiliaId, "Muse", null, "muse-fast", "muse-reasoning", 2048, true,
            "prot:chave-do-banco", "anco"));
        await banco.Db.SaveChangesAsync();
        var resolver = banco.CriarResolver();

        var opts = await resolver.ResolverAsync(CancellationToken.None);

        opts.Provider.Should().Be("Muse");
        opts.IsMuse.Should().BeTrue();
        opts.FastModel.Should().Be("muse-fast");
        opts.ReasoningModel.Should().Be("muse-reasoning");
        opts.MaxTokens.Should().Be(2048);
        opts.Enabled.Should().BeTrue();
        opts.ApiKey.Should().Be("chave-do-banco");
    }

    [Fact]
    public async Task ResolverAsync_ComChaveIlegivel_DeveTratarComoAusente()
    {
        await using var banco = await BancoTeste.CriarAsync();
        banco.Db.ConfiguracoesLlm.Add(ConfiguracaoLlm.Criar(
            banco.FamiliaId, "Anthropic", null, "haiku-banco", "sonnet-banco", 512, true,
            "valor-ilegivel", "1234"));
        await banco.Db.SaveChangesAsync();
        var resolver = banco.CriarResolver();

        var opts = await resolver.ResolverAsync(CancellationToken.None);

        opts.Provider.Should().Be("Anthropic");
        opts.FastModel.Should().Be("haiku-banco");
        opts.ApiKey.Should().BeEmpty();
    }

    [Fact]
    public async Task ResolverAsync_SemFamilia_DeveRetornarAppsettings()
    {
        await using var banco = await BancoTeste.CriarAsync(new UsuarioTeste(null));
        var resolver = banco.CriarResolver();

        var opts = await resolver.ResolverAsync(CancellationToken.None);

        opts.Provider.Should().Be("Anthropic");
        opts.ApiKey.Should().Be("appsettings-key");
    }

    [Fact]
    public async Task ResolverAsync_ComConfiguracaoDesabilitada_DeveRetornarEnabledFalse()
    {
        await using var banco = await BancoTeste.CriarAsync();
        banco.Db.ConfiguracoesLlm.Add(ConfiguracaoLlm.Criar(
            banco.FamiliaId, "OpenAiCompatible", "https://api.exemplo.com/v1", "fast-x", "reasoning-x", 100, false,
            null, null));
        await banco.Db.SaveChangesAsync();
        var resolver = banco.CriarResolver();

        var opts = await resolver.ResolverAsync(CancellationToken.None);

        opts.Provider.Should().Be("OpenAiCompatible");
        opts.BaseUrl.Should().Be("https://api.exemplo.com/v1");
        opts.Enabled.Should().BeFalse();
        opts.ApiKey.Should().BeEmpty();
    }
}
