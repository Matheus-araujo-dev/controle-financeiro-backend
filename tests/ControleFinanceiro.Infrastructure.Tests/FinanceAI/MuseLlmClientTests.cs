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

    /// <summary>
    /// Provedor de serviços + banco SQLite em arquivo temporário. Cada DbContext
    /// abre a sua própria conexão: o polling do cliente e o "worker" simulado
    /// rodam em paralelo, e uma única <see cref="SqliteConnection"/> compartilhada
    /// não é thread-safe (falhava de forma intermitente com "SQLite Error 5").
    /// </summary>
    private sealed class BancoTeste : IAsyncDisposable
    {
        private readonly ServiceProvider _provider;
        private readonly string _arquivo;
        private readonly AsyncServiceScope _scope;

        private BancoTeste(ServiceProvider provider, string arquivo, AsyncServiceScope scope)
        {
            _provider = provider;
            _arquivo = arquivo;
            _scope = scope;
        }

        public static async Task<BancoTeste> CriarAsync(Guid familiaId)
        {
            var arquivo = Path.Combine(Path.GetTempPath(), $"muse-teste-{Guid.NewGuid():N}.db");
            var connectionString = new SqliteConnectionStringBuilder
            {
                DataSource = arquivo,
                Pooling = false,
                DefaultTimeout = 30
            }.ToString();

            var services = new ServiceCollection();
            services.AddSingleton<IClock, RelogioTempoReal>();
            services.AddSingleton<ICurrentUser>(new UsuarioTeste(familiaId));
            services.AddDbContext<AppDbContext>(options => options.UseSqlite(connectionString));
            services.AddScoped<IAppDbContext>(sp => sp.GetRequiredService<AppDbContext>());

            var provider = services.BuildServiceProvider();
            await using (var scope = provider.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                await db.Database.EnsureCreatedAsync();
            }

            var scopeLongo = provider.CreateAsyncScope();
            return new BancoTeste(provider, arquivo, scopeLongo);
        }

        public MuseLlmClient CriarClient(TimeSpan tempoMaximoEspera, TimeSpan intervaloPolling, TimeSpan? tempoMaximoTotal = null)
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
                intervaloPolling,
                tempoMaximoTotal);
        }

        public async Task<int> ContarSolicitacoesAsync()
        {
            await using var scope = _provider.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            return await db.MuseLlmSolicitacoes.IgnoreQueryFilters().CountAsync();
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
            foreach (var caminho in new[] { _arquivo, _arquivo + "-wal", _arquivo + "-shm", _arquivo + "-journal" })
            {
                if (File.Exists(caminho))
                    File.Delete(caminho);
            }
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
    public async Task CompleteAsync_DeveRespeitarTempoTotalDaRequisicaoEntreRodadas()
    {
        // PERF-09: o agente faz várias rodadas na mesma requisição; a espera somada não pode passar do teto.
        await using var banco = await BancoTeste.CriarAsync(Guid.NewGuid());
        var client = banco.CriarClient(TimeSpan.FromSeconds(30), TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(500));
        var relogio = System.Diagnostics.Stopwatch.StartNew();

        await ((Func<Task>)(() => client.CompleteAsync(PerguntaSimples(), CancellationToken.None)))
            .Should().ThrowAsync<LlmUnavailableException>();
        await ((Func<Task>)(() => client.CompleteAsync(PerguntaSimples(), CancellationToken.None)))
            .Should().ThrowAsync<LlmUnavailableException>();

        relogio.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(10));
        (await banco.ContarSolicitacoesAsync()).Should().Be(1, "a segunda rodada não deve nem ser enfileirada");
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
