using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Infrastructure.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ControleFinanceiro.Api.Tests.Infrastructure;

/// <summary>
/// Host de teste da API. Cada fábrica usa um banco próprio (PostgreSQL com nome único ou SQLite
/// in-memory), criado uma única vez quando o host sobe. <see cref="ResetDatabaseAsync"/> limpa os
/// dados com TRUNCATE (PostgreSQL) em vez de recriar o schema, e as classes de teste rodam em
/// paralelo (ver AssemblyInfo.cs), pois não compartilham banco.
/// </summary>
public sealed class CustomWebApplicationFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    private const string DevelopmentUserHeader = "X-Debug-User";

    /// <summary>True quando os testes rodam contra PostgreSQL real; false em SQLite.</summary>
    public static bool UsesPostgres => TestDatabaseProvider.UsesPostgres;

    private readonly Action<IServiceCollection>? _configureAdditionalServices;
    private readonly string? _pgConnectionString;
    private readonly List<SqliteConnection> _sqliteConnections = [];
    private readonly SemaphoreSlim _schemaGate = new(1, 1);
    private bool _schemaPostgresCriado;

    public CustomWebApplicationFactory()
        : this(null)
    {
    }

    internal CustomWebApplicationFactory(Action<IServiceCollection>? configureAdditionalServices = null)
    {
        _configureAdditionalServices = configureAdditionalServices;
        _pgConnectionString = TestDatabaseProvider.CriarConnectionStringPostgres("cf_api_tests");
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:DefaultConnection", _pgConnectionString ?? "Host=unused;Database=unused;");
        builder.UseSetting("Auth:Mode", "Development");
        builder.ConfigureLogging(logging =>
        {
            logging.ClearProviders();
            logging.AddConsole();
        });
        builder.ConfigureServices(services =>
        {
            services.RemoveAll<IHostedService>();

            var descriptorsToRemove = services
                .Where(descriptor =>
                    descriptor.ServiceType == typeof(DbContextOptions<AppDbContext>) ||
                    descriptor.ServiceType == typeof(AppDbContext) ||
                    descriptor.ServiceType == typeof(IAppDbContext) ||
                    (descriptor.ServiceType.IsGenericType &&
                     descriptor.ServiceType.GetGenericTypeDefinition() == typeof(IDbContextOptionsConfiguration<>) &&
                     descriptor.ServiceType.GenericTypeArguments[0] == typeof(AppDbContext)))
                .ToArray();

            foreach (var descriptor in descriptorsToRemove)
            {
                services.Remove(descriptor);
            }

            if (_pgConnectionString is not null)
            {
                var connectionString = _pgConnectionString;
                services.AddDbContext<AppDbContext>(options =>
                    options.UseNpgsql(connectionString, pg => pg.CommandTimeout(180)));
            }
            else
            {
                // Cada host (inclusive os derivados por WithWebHostBuilder) tem a sua conexão in-memory;
                // a variável local evita que um host derivado troque o banco do host original.
                var connection = new SqliteConnection("DataSource=:memory:");
                connection.Open();
                lock (_sqliteConnections)
                {
                    _sqliteConnections.Add(connection);
                }

                services.AddDbContext<AppDbContext>(options => options.UseSqlite(connection));
            }

            services.AddScoped<IAppDbContext>(serviceProvider => serviceProvider.GetRequiredService<AppDbContext>());
            _configureAdditionalServices?.Invoke(services);
        });
    }

    /// <summary>
    /// Cria o schema quando o host sobe (uma vez por banco), em vez de dentro de ConfigureServices.
    /// Hosts derivados por WithWebHostBuilder também passam por aqui e reutilizam o banco do PostgreSQL.
    /// </summary>
    protected override IHost CreateHost(IHostBuilder builder)
    {
        var host = base.CreateHost(builder);
        using var scope = host.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        if (_pgConnectionString is null)
        {
            dbContext.Database.EnsureCreated();
            return host;
        }

        _schemaGate.Wait();
        try
        {
            if (!_schemaPostgresCriado)
            {
                dbContext.Database.EnsureDeleted();
                dbContext.Database.EnsureCreated();
                _schemaPostgresCriado = true;
            }
        }
        finally
        {
            _schemaGate.Release();
        }

        return host;
    }

    public async Task InitializeAsync()
    {
        await ResetDatabaseAsync();
    }

    async Task IAsyncLifetime.DisposeAsync() => await DisposeAsync();

    /// <summary>
    /// Também é o caminho de <c>await using</c>: apaga o banco do PostgreSQL criado por esta fábrica.
    /// </summary>
    public override async ValueTask DisposeAsync()
    {
        if (_pgConnectionString is not null && _schemaPostgresCriado)
        {
            using var scope = Services.CreateScope();
            var dbContext = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await dbContext.Database.EnsureDeletedAsync();
        }

        await base.DisposeAsync();

        List<SqliteConnection> conexoes;
        lock (_sqliteConnections)
        {
            conexoes = [.. _sqliteConnections];
            _sqliteConnections.Clear();
        }

        foreach (var connection in conexoes)
        {
            await connection.DisposeAsync();
        }

        _schemaGate.Dispose();
    }

    /// <summary>
    /// Deixa o banco vazio, só com os dados de seed do modelo. No PostgreSQL usa TRUNCATE ... RESTART
    /// IDENTITY CASCADE nas tabelas de dados (o schema é criado uma única vez); no SQLite in-memory
    /// recria o schema, que é barato.
    /// </summary>
    public async Task ResetDatabaseAsync()
    {
        using var scope = Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        if (_pgConnectionString is null)
        {
            await dbContext.Database.EnsureDeletedAsync();
            await dbContext.Database.EnsureCreatedAsync();
            return;
        }

        await TestDatabaseReset.TruncarAsync(dbContext);
    }

    public new HttpClient CreateClient()
    {
        return CreateAuthenticatedClient("test-user");
    }

    public new HttpClient CreateClient(WebApplicationFactoryClientOptions options)
    {
        var client = base.CreateClient(options);
        Authenticate(client, "test-user");
        return client;
    }

    public HttpClient CreateAuthenticatedClient(string user = "test-user")
    {
        var client = base.CreateClient();
        Authenticate(client, user);
        return client;
    }

    public HttpClient CreateAnonymousClient()
    {
        var client = base.CreateClient();
        client.DefaultRequestHeaders.Remove(DevelopmentUserHeader);
        return client;
    }

    private static void Authenticate(HttpClient client, string user)
    {
        client.DefaultRequestHeaders.Remove(DevelopmentUserHeader);
        client.DefaultRequestHeaders.Add(DevelopmentUserHeader, user);
    }
}
