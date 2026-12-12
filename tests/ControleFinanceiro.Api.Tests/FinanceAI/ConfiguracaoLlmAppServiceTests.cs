using ControleFinanceiro.Application.Common.Exceptions;
using ControleFinanceiro.Application.FinanceAI;
using ControleFinanceiro.Contracts.FinanceAI;
using ControleFinanceiro.Domain.FinanceAI;
using ControleFinanceiro.Infrastructure.Persistence;
using ControleFinanceiro.SharedKernel.Abstractions;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace ControleFinanceiro.Api.Tests.FinanceAI;

/// <summary>
/// Testa o ConfiguracaoLlmAppService contra um AppDbContext real em SQLite em memória.
/// </summary>
public sealed class ConfiguracaoLlmAppServiceTests
{
    private sealed class UsuarioTeste(Guid? familiaId, string? papel) : ICurrentUser
    {
        public bool IsAuthenticated => familiaId is not null;

        public string? UserId => "usuario-teste";

        public string? UserEmail => "teste@teste.local";

        public Guid? WorkspaceId => familiaId;

        public Guid? FamiliaId => familiaId;

        public string? Papel => papel;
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

    private static readonly DateTime Agora = new(2026, 12, 9, 12, 0, 0, DateTimeKind.Utc);

    private sealed class BancoTeste : IAsyncDisposable
    {
        private readonly SqliteConnection _connection;

        public AppDbContext Db { get; }

        public RelogioFixo Relogio { get; } = new(Agora);

        public Guid FamiliaId { get; } = Guid.NewGuid();

        private BancoTeste(SqliteConnection connection, AppDbContext db, RelogioFixo relogio, Guid familiaId)
        {
            _connection = connection;
            Db = db;
            Relogio = relogio;
            FamiliaId = familiaId;
        }

        public static async Task<BancoTeste> CriarAsync()
        {
            var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync();
            var relogio = new RelogioFixo(Agora);
            var familiaId = Guid.NewGuid();
            var options = new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite(connection)
                .Options;
            var db = new AppDbContext(options, relogio, new UsuarioTeste(familiaId, "Administrador"));
            await db.Database.EnsureCreatedAsync();
            return new BancoTeste(connection, db, relogio, familiaId);
        }

        public ConfiguracaoLlmAppService CriarService(ICurrentUser? usuario = null, LlmOptions? appsettings = null) =>
            new(
                Db,
                usuario ?? new UsuarioTeste(FamiliaId, "Administrador"),
                Relogio,
                new ProtetorFalso(),
                Options.Create(appsettings ?? new LlmOptions
                {
                    Provider = "Anthropic",
                    FastModel = "claude-haiku-4-5-20251001",
                    ReasoningModel = "claude-sonnet-4-6",
                    MaxTokens = 1024,
                    Enabled = false,
                    ApiKey = "appsettings-key"
                }));

        public async Task SemearPendenteAsync(DateTime expiraEm)
        {
            Db.MuseLlmSolicitacoes.Add(MuseLlmSolicitacao.Criar(FamiliaId, "{}", Agora, expiraEm));
            await Db.SaveChangesAsync();
        }

        public async ValueTask DisposeAsync()
        {
            await Db.DisposeAsync();
            await _connection.DisposeAsync();
        }
    }

    private static SalvarConfiguracaoLlmRequest PedidoMuse(string? chave = null, bool limparChave = false) =>
        new("Muse", null, "muse-fast", "muse-reasoning", 2048, true, chave, limparChave);

    [Fact]
    public async Task ObterAsync_SemConfiguracao_DeveRetornarAppsettings()
    {
        await using var banco = await BancoTeste.CriarAsync();
        var service = banco.CriarService();

        var resposta = await service.ObterAsync(CancellationToken.None);

        resposta.Provider.Should().Be("Anthropic");
        resposta.FastModel.Should().Be("claude-haiku-4-5-20251001");
        resposta.ReasoningModel.Should().Be("claude-sonnet-4-6");
        resposta.MaxTokens.Should().Be(1024);
        resposta.Enabled.Should().BeFalse();
        resposta.TemChaveConfigurada.Should().BeTrue();
        resposta.Ultimos4DaChave.Should().BeNull();
        resposta.OrigemConfiguracao.Should().Be("appsettings");
        resposta.SolicitacoesMusePendentes.Should().Be(0);
        resposta.AtualizadoEm.Should().BeNull();
    }

    [Fact]
    public async Task ObterAsync_ComPendente_DeveContarSolicitacoesNaoExpiradas()
    {
        await using var banco = await BancoTeste.CriarAsync();
        await banco.SemearPendenteAsync(Agora.AddHours(1));
        await banco.SemearPendenteAsync(Agora.AddHours(-1));
        var service = banco.CriarService();

        var resposta = await service.ObterAsync(CancellationToken.None);

        resposta.SolicitacoesMusePendentes.Should().Be(1);
    }

    [Fact]
    public async Task SalvarAsync_Novo_DeveCriarComChaveProtegidaEUltimos4()
    {
        await using var banco = await BancoTeste.CriarAsync();
        var service = banco.CriarService();

        var resposta = await service.SalvarAsync(PedidoMuse("sk-teste-1234"), CancellationToken.None);

        resposta.Provider.Should().Be("Muse");
        resposta.OrigemConfiguracao.Should().Be("banco");
        resposta.TemChaveConfigurada.Should().BeTrue();
        resposta.Ultimos4DaChave.Should().Be("1234");
        resposta.MaxTokens.Should().Be(2048);
        resposta.Enabled.Should().BeTrue();

        var salvo = await banco.Db.ConfiguracoesLlm.AsNoTracking().FirstAsync();
        salvo.ChaveProtegida.Should().Be("prot:sk-teste-1234");
        salvo.ChaveUltimos4.Should().Be("1234");
        salvo.FamiliaId.Should().Be(banco.FamiliaId);
    }

    [Fact]
    public async Task SalvarAsync_SemChave_DeveManterChaveAnterior()
    {
        await using var banco = await BancoTeste.CriarAsync();
        var service = banco.CriarService();
        await service.SalvarAsync(PedidoMuse("sk-teste-1234"), CancellationToken.None);

        var resposta = await service.SalvarAsync(PedidoMuse(), CancellationToken.None);

        resposta.TemChaveConfigurada.Should().BeTrue();
        resposta.Ultimos4DaChave.Should().Be("1234");

        var salvo = await banco.Db.ConfiguracoesLlm.AsNoTracking().FirstAsync();
        salvo.ChaveProtegida.Should().Be("prot:sk-teste-1234");
    }

    [Fact]
    public async Task SalvarAsync_ComLimparChave_DeveRemoverChave()
    {
        await using var banco = await BancoTeste.CriarAsync();
        var service = banco.CriarService();
        await service.SalvarAsync(PedidoMuse("sk-teste-1234"), CancellationToken.None);

        var resposta = await service.SalvarAsync(PedidoMuse(limparChave: true), CancellationToken.None);

        resposta.TemChaveConfigurada.Should().BeFalse();
        resposta.Ultimos4DaChave.Should().BeNull();

        var salvo = await banco.Db.ConfiguracoesLlm.AsNoTracking().FirstAsync();
        salvo.ChaveProtegida.Should().BeNull();
    }

    [Fact]
    public async Task SalvarAsync_ProvedorInvalido_DeveLancarValidacao()
    {
        await using var banco = await BancoTeste.CriarAsync();
        var service = banco.CriarService();
        var pedido = new SalvarConfiguracaoLlmRequest("MiniMax", null, "fast", "reasoning", 1024, true, null, false);

        var act = () => service.SalvarAsync(pedido, CancellationToken.None);

        await act.Should().ThrowAsync<ApplicationValidationException>();
    }

    [Fact]
    public async Task SalvarAsync_OpenAiCompatibleSemBaseUrl_DeveLancarValidacao()
    {
        await using var banco = await BancoTeste.CriarAsync();
        var service = banco.CriarService();
        var pedido = new SalvarConfiguracaoLlmRequest("OpenAiCompatible", null, "fast", "reasoning", 1024, true, null, false);

        var act = () => service.SalvarAsync(pedido, CancellationToken.None);

        await act.Should().ThrowAsync<ApplicationValidationException>();
    }

    [Fact]
    public async Task SalvarAsync_MaxTokensForaDoIntervalo_DeveLancarValidacao()
    {
        await using var banco = await BancoTeste.CriarAsync();
        var service = banco.CriarService();
        var pedido = new SalvarConfiguracaoLlmRequest("Muse", null, "fast", "reasoning", 0, true, null, false);

        var act = () => service.SalvarAsync(pedido, CancellationToken.None);

        await act.Should().ThrowAsync<ApplicationValidationException>();
    }

    [Fact]
    public async Task ObterAsync_UsuarioNaoAdministrador_DeveLancarProibido()
    {
        await using var banco = await BancoTeste.CriarAsync();
        var membro = new UsuarioTeste(banco.FamiliaId, "Membro");
        var service = banco.CriarService(membro);

        var act = () => service.ObterAsync(CancellationToken.None);

        // CC-09: permissão é 403, não erro de validação.
        await act.Should().ThrowAsync<ForbiddenException>();
    }

    [Fact]
    public async Task ObterAsync_UsuarioSemFamilia_DeveLancarAutenticacao()
    {
        await using var banco = await BancoTeste.CriarAsync();
        var semFamilia = new UsuarioTeste(null, "Administrador");
        var service = banco.CriarService(semFamilia);

        var act = () => service.ObterAsync(CancellationToken.None);

        await act.Should().ThrowAsync<AuthenticationFailedException>();
    }

    [Fact]
    public async Task RemoverAsync_ComConfiguracao_DeveVoltarParaAppsettings()
    {
        await using var banco = await BancoTeste.CriarAsync();
        var service = banco.CriarService();
        await service.SalvarAsync(PedidoMuse("sk-teste-1234"), CancellationToken.None);

        var removido = await service.RemoverAsync(CancellationToken.None);
        var removidoNovamente = await service.RemoverAsync(CancellationToken.None);

        removido.Should().BeTrue();
        removidoNovamente.Should().BeFalse();

        var resposta = await service.ObterAsync(CancellationToken.None);
        resposta.OrigemConfiguracao.Should().Be("appsettings");
    }
}
