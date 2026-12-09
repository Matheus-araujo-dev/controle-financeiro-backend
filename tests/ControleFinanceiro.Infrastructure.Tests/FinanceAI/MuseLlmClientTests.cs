using System.Text.Json;
using System.Text.Json.Serialization;
using ControleFinanceiro.Application.Common.Exceptions;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.FinanceAI;
using ControleFinanceiro.Domain.FinanceAI;
using ControleFinanceiro.Infrastructure.FinanceAI;
using ControleFinanceiro.Infrastructure.Persistence;
using ControleFinanceiro.SharedKernel.Abstractions;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace ControleFinanceiro.Infrastructure.Tests.FinanceAI;

/// <summary>
/// Testa o cliente do provedor "Muse" (fila em muse_llm_solicitacoes + polling)
/// contra um AppDbContext real em SQLite em memória.
/// </summary>
public sealed class MuseLlmClientTests
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private sealed class UsuarioTeste(Guid familiaId) : ICurrentUser
    {
        public bool IsAuthenticated => true;

        public string? UserId => "usuario-teste";

        public string? UserEmail => "teste@teste.local";

        public Guid? WorkspaceId => familiaId;

        public Guid? FamiliaId => familiaId;

        public string? Papel => null;
    }

    private sealed class RelogioTempoReal : IClock
    {
        public DateTime UtcNow => DateTime.UtcNow;
    }

    /// <summary>Provedor de serviços + conexão SQLite compartilhada (banco em memória).</summary>
    private sealed class BancoTeste : IAsyncDisposable
    {
        private readonly ServiceProvider _provider;
        private readonly SqliteConnection _connection;
        private readonly AsyncServiceScope _scope;

        private BancoTeste(ServiceProvider provider, SqliteConnection connection, AsyncServiceScope scope)
        {
            _provider = provider;
            _connection = connection;
            _scope = scope;
        }

        public static async Task<BancoTeste> CriarAsync(Guid familiaId)
        {
            var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync();

            var services = new ServiceCollection();
            services.AddSingleton<IClock, RelogioTempoReal>();
            services.AddSingleton<ICurrentUser>(new UsuarioTeste(familiaId));
            services.AddDbContext<AppDbContext>(options => options.UseSqlite(connection));
            services.AddScoped<IAppDbContext>(sp => sp.GetRequiredService<AppDbContext>());

            var provider = services.BuildServiceProvider();
            await using (var scope = provider.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                await db.Database.EnsureCreatedAsync();
            }

            var scopeLongo = provider.CreateAsyncScope();
            return new BancoTeste(provider, connection, scopeLongo);
        }

        public MuseLlmClient CriarClient(TimeSpan tempoMaximoEspera, TimeSpan intervaloPolling)
        {
            var db = _scope.ServiceProvider.GetRequiredService<IAppDbContext>();
            var usuario = _provider.GetRequiredService<ICurrentUser>();
            return new MuseLlmClient(
                _provider.GetRequiredService<IServiceScopeFactory>(),
                db,
                usuario,
                _provider.GetRequiredService<IClock>(),
                NullLogger<MuseLlmClient>.Instance,
                tempoMaximoEspera,
                intervaloPolling);
        }

        public async Task<MuseLlmSolicitacao?> BuscarSolicitacaoAsync()
        {
            await using var scope = _provider.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            return await db.MuseLlmSolicitacoes
                .IgnoreQueryFilters()
                .AsNoTracking()
                .FirstOrDefaultAsync();
        }

        /// <summary>Simula o worker: aguarda a solicitação aparecer e a marca como respondida.</summary>
        public async Task ResponderComoWorkerAsync(string responseJson, CancellationToken cancellationToken)
        {
            await using var scope = _provider.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

            MuseLlmSolicitacao? solicitacao = null;
            for (var tentativa = 0; tentativa < 100 && solicitacao is null; tentativa++)
            {
                await Task.Delay(50, cancellationToken);
                solicitacao = await db.MuseLlmSolicitacoes
                    .IgnoreQueryFilters()
                    .FirstOrDefaultAsync(cancellationToken);
            }

            solicitacao.Should().NotBeNull();
            solicitacao!.MarcarRespondida(responseJson, DateTime.UtcNow);
            await db.SaveChangesAsync(cancellationToken);
        }

        public async ValueTask DisposeAsync()
        {
            await _scope.DisposeAsync();
            await _provider.DisposeAsync();
            await _connection.DisposeAsync();
        }
    }

    private static LlmRequest PerguntaSimples() =>
        new(LlmModelTier.Fast, "system", [new LlmMessage(LlmRole.User, "olá")]);

    [Fact]
    public async Task CompleteAsync_ComRespostaDoWorker_DeveRetornarCompletion()
    {
        await using var banco = await BancoTeste.CriarAsync(Guid.NewGuid());
        var client = banco.CriarClient(TimeSpan.FromSeconds(10), TimeSpan.FromMilliseconds(50));

        var completionEsperada = new LlmCompletion("resposta do worker", [], new LlmUsage(3, 5), "end_turn");
        var responder = banco.ResponderComoWorkerAsync(
            JsonSerializer.Serialize(completionEsperada, JsonOpts),
            CancellationToken.None);

        var completion = await client.CompleteAsync(PerguntaSimples(), CancellationToken.None);
        await responder;

        completion.Text.Should().Be("resposta do worker");
        completion.StopReason.Should().Be("end_turn");
        completion.Usage.InputTokens.Should().Be(3);
        completion.Usage.OutputTokens.Should().Be(5);
    }

    [Fact]
    public async Task CompleteAsync_SemResposta_DeveLancarLlmUnavailable503EMarcarExpirada()
    {
        await using var banco = await BancoTeste.CriarAsync(Guid.NewGuid());
        var client = banco.CriarClient(TimeSpan.FromMilliseconds(600), TimeSpan.FromMilliseconds(50));

        var act = () => client.CompleteAsync(PerguntaSimples(), CancellationToken.None);

        var excecao = await act.Should().ThrowAsync<LlmUnavailableException>();
        excecao.Which.ProviderStatusCode.Should().Be(503);

        var solicitacao = await banco.BuscarSolicitacaoAsync();
        solicitacao.Should().NotBeNull();
        solicitacao!.Status.Should().Be(StatusMuseSolicitacao.Expirada);
    }

    [Fact]
    public async Task CompleteAsync_ComRespostaInvalida_DeveLancarLlmUnavailable503()
    {
        await using var banco = await BancoTeste.CriarAsync(Guid.NewGuid());
        var client = banco.CriarClient(TimeSpan.FromSeconds(10), TimeSpan.FromMilliseconds(50));

        var responder = banco.ResponderComoWorkerAsync("{json inválido", CancellationToken.None);

        var act = () => client.CompleteAsync(PerguntaSimples(), CancellationToken.None);

        var excecao = await act.Should().ThrowAsync<LlmUnavailableException>();
        excecao.Which.ProviderStatusCode.Should().Be(503);
        await responder;
    }
}
