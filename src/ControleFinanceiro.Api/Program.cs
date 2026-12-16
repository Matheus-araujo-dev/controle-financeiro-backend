using ControleFinanceiro.Api.Authentication;
using ControleFinanceiro.Api.Configuration;
using ControleFinanceiro.Api.Extensions;
using ControleFinanceiro.Api.Middleware;
using ControleFinanceiro.Api.Swagger;
using ControleFinanceiro.Application;
using ControleFinanceiro.Application.Common.FeatureFlags;
using ControleFinanceiro.Infrastructure;
using ControleFinanceiro.Infrastructure.Persistence;
using ControleFinanceiro.Api.Logging;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;
using Microsoft.OpenApi.Models;
using Serilog;
using System.Security.Claims;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;

var builder = WebApplication.CreateBuilder(args);

builder.Configuration.AddJsonFile("appsettings.Local.json", optional: true, reloadOnChange: true);
builder.Configuration.AddEnvironmentVariables();

if (args.Length > 0)
{
    builder.Configuration.AddCommandLine(args);
}

var connectionString = builder.Configuration.GetConnectionString("DefaultConnection");
if (connectionString?.Contains("${DB_PASSWORD}") == true)
{
    var dbPassword = Environment.GetEnvironmentVariable("DB_PASSWORD")
        ?? throw new InvalidOperationException("A variável de ambiente DB_PASSWORD deve estar configurada para expandir ${DB_PASSWORD} na connection string.");
    builder.Configuration["ConnectionStrings:DefaultConnection"] = connectionString.Replace("${DB_PASSWORD}", dbPassword);
}

Log.Logger = SerilogConfiguracao
    .Configurar(new LoggerConfiguration(), builder.Configuration, builder.Environment)
    .CreateLogger();

builder.Host.UseSerilog();

builder.Services.Configure<AuthOptions>(builder.Configuration.GetSection(AuthOptions.SectionName));
builder.Services.Configure<ControleFinanceiro.Application.Common.RetencaoDadosOptions>(
    builder.Configuration.GetSection(ControleFinanceiro.Application.Common.RetencaoDadosOptions.SectionName));
// Parâmetros do trabalhador de importação de fatura e do limite das sugestões no envio: ajustáveis
// por configuração (ImportacaoFatura:Trabalhador e ImportacaoFatura:Sugestoes), sem novo deploy de código.
builder.Services.Configure<ControleFinanceiro.Application.Conciliacao.ImportacaoFaturaExecutorOptions>(
    builder.Configuration.GetSection("ImportacaoFatura:Trabalhador"));
builder.Services.Configure<ControleFinanceiro.Application.Conciliacao.ConciliacaoSugestaoOptions>(
    builder.Configuration.GetSection("ImportacaoFatura:Sugestoes"));
builder.Services.Configure<WhatsappWebhookOptions>(builder.Configuration.GetSection(WhatsappWebhookOptions.SectionName));
builder.Services.AddFeatureFlags(builder.Configuration);
builder.Services.AddObservability(builder.Configuration);
builder.Services.AddMemoryCache();
builder.Services.AddResponseCompression(options =>
{
    options.EnableForHttps = true;
    options.Providers.Add<BrotliCompressionProvider>();
    options.Providers.Add<GzipCompressionProvider>();
    options.MimeTypes = ResponseCompressionDefaults.MimeTypes.Concat(["application/json"]);
});
builder.Services.Configure<BrotliCompressionProviderOptions>(o => o.Level = System.IO.Compression.CompressionLevel.Fastest);
builder.Services.Configure<GzipCompressionProviderOptions>(o => o.Level = System.IO.Compression.CompressionLevel.Fastest);
builder.Services.AddApplication();
builder.Services.AddInfrastructure(builder.Configuration);
builder.Services.AddApiFoundation(builder.Configuration, builder.Environment);
builder.Services.AddAuthorization();
builder.Services.AddScoped<ControleFinanceiro.Api.Mcp.McpServidor>();
builder.Services.AddSingleton<ControleFinanceiro.Api.Mcp.McpLimiteChamadas>();
builder.Services.AddHsts(options =>
{
    options.MaxAge = TimeSpan.FromDays(365);
    options.IncludeSubDomains = true;
});
builder.Services.AddScoped<ControleFinanceiro.Api.Authentication.RefreshTokenCookie>();
builder.Services.AddRateLimiter(options =>
{
    var rateLimitPolicies = RateLimitPolicies.Policies;

    // Freio para todas as rotas, somado à política do endpoint (SEG-29). Health checks ficam fora.
    options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
        context.Request.Path.StartsWithSegments("/health")
            ? RateLimitPartition.GetNoLimiter("health")
            : RateLimitPartition.GetFixedWindowLimiter("global:" + GetPartitionKey(context), _ => rateLimitPolicies[RateLimitPolicies.GlobalPolicy]));

    options.AddPolicy(RateLimitPolicies.UploadPolicy, context =>
        RateLimitPartition.GetFixedWindowLimiter(GetPartitionKey(context), _ => rateLimitPolicies[RateLimitPolicies.UploadPolicy]));

    options.AddPolicy(RateLimitPolicies.McpPolicy, context =>
        RateLimitPartition.GetFixedWindowLimiter(GetPartitionKey(context), _ => rateLimitPolicies[RateLimitPolicies.McpPolicy]));

    options.AddPolicy(RateLimitPolicies.LoginPolicy, context =>
        RateLimitPartition.GetFixedWindowLimiter(GetPartitionKey(context), _ => rateLimitPolicies[RateLimitPolicies.LoginPolicy]));

    options.AddPolicy(RateLimitPolicies.SessaoPolicy, context =>
        RateLimitPartition.GetFixedWindowLimiter(GetPartitionKey(context), _ => rateLimitPolicies[RateLimitPolicies.SessaoPolicy]));

    options.AddPolicy(RateLimitPolicies.StrictPolicy, context =>
        RateLimitPartition.GetFixedWindowLimiter(GetPartitionKey(context), _ => rateLimitPolicies[RateLimitPolicies.StrictPolicy]));

    options.AddPolicy(RateLimitPolicies.StandardPolicy, context =>
        RateLimitPartition.GetFixedWindowLimiter(GetPartitionKey(context), _ => rateLimitPolicies[RateLimitPolicies.StandardPolicy]));

    options.AddPolicy(RateLimitPolicies.RelaxedPolicy, context =>
        RateLimitPartition.GetFixedWindowLimiter(GetPartitionKey(context), _ => rateLimitPolicies[RateLimitPolicies.RelaxedPolicy]));

    options.AddPolicy(RateLimitPolicies.AiPolicy, context =>
        RateLimitPartition.GetFixedWindowLimiter(GetPartitionKey(context), _ => rateLimitPolicies[RateLimitPolicies.AiPolicy]));

    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.OnRejected = async (context, cancellationToken) =>
    {
        if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
        {
            context.HttpContext.Response.Headers.RetryAfter = ((int)Math.Ceiling(retryAfter.TotalSeconds)).ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        await context.HttpContext.Response.WriteAsJsonAsync(
            new ControleFinanceiro.Contracts.Errors.ApiErrorResponse(
                "RATE_LIMITED",
                "Muitas requisições em pouco tempo. Aguarde alguns instantes e tente de novo.",
                new Dictionary<string, string[]>(),
                context.HttpContext.TraceIdentifier),
            cancellationToken);
    };
});

static string GetPartitionKey(HttpContext httpContext)
{
    if (httpContext.User.Identity?.IsAuthenticated == true)
    {
        // API key ligada a um membro usa o id do membro como "sub": a cota segue por chave.
        var apiKeyId = httpContext.User.FindFirstValue("api_key_id");
        var userId = (apiKeyId is null ? null : $"apikey:{apiKeyId}")
                     ?? httpContext.User.FindFirstValue(ClaimTypes.NameIdentifier)
                     ?? httpContext.User.FindFirstValue("sub")
                     ?? httpContext.User.FindFirstValue("userId");
        var workspaceId = httpContext.User.FindFirstValue("workspaceId") ?? httpContext.User.FindFirstValue("familiaId");

        if (!string.IsNullOrEmpty(userId))
        {
            // Partition per workspace+user to isolate rate limits across workspaces.
            return string.IsNullOrEmpty(workspaceId)
                ? $"user:{userId}"
                : $"workspace:{workspaceId}:user:{userId}";
        }
    }

    return httpContext.Connection.RemoteIpAddress?.ToString()
           ?? httpContext.Request.Headers.Host.ToString();
}
var healthChecks = builder.Services.AddHealthChecks()
    .AddDbContextCheck<AppDbContext>("database", tags: ["db", "postgres"])
    .AddCheck("self", () => HealthCheckResult.Healthy("API is running"), tags: ["self", "live"])
    .AddCheck<ControleFinanceiro.Api.BackgroundServices.MigracoesHealthCheck>("migrations", tags: ["db", "ready"]);

healthChecks.AddCheck<DistributedCacheHealthCheck>("cache", tags: ["cache", "infra"]);
if (!builder.Environment.IsEnvironment("Testing"))
{
    builder.Services.AddSingleton<ControleFinanceiro.Api.BackgroundServices.EstadoMigracoes>();
    builder.Services.AddHostedService<ControleFinanceiro.Api.BackgroundServices.MigrationStartupService>();
}
else
{
    builder.Services.AddSingleton(ControleFinanceiro.Api.BackgroundServices.EstadoMigracoes.JaConcluidas());
}
builder.Services.AddHostedService<ControleFinanceiro.Api.BackgroundServices.RecorrenciaMensalWorker>();
builder.Services.AddHostedService<ControleFinanceiro.Api.BackgroundServices.AtualizacaoStatusContasWorker>();
builder.Services.AddHostedService<ControleFinanceiro.Api.BackgroundServices.TransicaoStatusFuturoWorker>();
builder.Services.AddHostedService<ControleFinanceiro.Api.BackgroundServices.LimpezaSegurancaWorker>();
builder.Services.AddHostedService<ControleFinanceiro.Api.BackgroundServices.ImportacaoFaturaWorker>();
builder.Services.AddControllers(options =>
    {
        options.Filters.Add<ControleFinanceiro.Api.Filters.PapelEscritaFilter>();
        options.Filters.Add<ControleFinanceiro.Api.Filters.ValidacaoRequestFilter>();
        options.Filters.Add<ControleFinanceiro.Api.Filters.OperacaoDesfazivelFilter>();
    })
    .AddJsonOptions(options =>
    {
        options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter());
    });
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
{
    options.SwaggerDoc("v1", new OpenApiInfo
    {
        Title = "Controle Financeiro API",
        Version = "v1",
        Description = "Bootstrap inicial do backend do controle financeiro."
    });

    options.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
    {
        Type = SecuritySchemeType.Http,
        Scheme = "bearer",
        BearerFormat = "JWT",
        In = ParameterLocation.Header,
        Name = "Authorization",
        Description = "Use um token Bearer quando a API estiver configurada em modo JwtBearer/Auth0."
    });

    options.AddSecurityDefinition("ApiKey", new OpenApiSecurityScheme
    {
        Type = SecuritySchemeType.ApiKey,
        In = ParameterLocation.Header,
        Name = "X-Api-Key",
        Description = "API Key para agentes de serviço (WhatsApp, automações)."
    });

    if (builder.Environment.IsDevelopment())
    {
        options.AddSecurityDefinition("DebugUser", new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.ApiKey,
            In = ParameterLocation.Header,
            Name = builder.Configuration[$"{AuthOptions.SectionName}:{nameof(AuthOptions.DevelopmentUserHeader)}"]
                ?? new AuthOptions().DevelopmentUserHeader,
            Description = "Use o header de desenvolvimento para autenticar localmente quando a API estiver em modo Development."
        });
    }

    options.OperationFilter<AuthorizeOperationFilter>();
});

var app = builder.Build();

// A API fica atrás do proxy de borda da hospedagem: sem isto, todo cliente anônimo aparece
// com o IP do proxy e divide o mesmo balde de rate limit (login e refresh incluídos).
// Saltos e redes confiáveis vêm de ProxyReverso (ARQ-01 do frontend: Vercel + borda = 2 saltos).
var proxyReverso = app.Configuration.GetSection(ProxyReversoOptions.SectionName).Get<ProxyReversoOptions>()
    ?? new ProxyReversoOptions();
app.UseForwardedHeaders(proxyReverso.CriarOpcoes());
// Valor inválido em Auth:RefreshCookieSameSite falha na subida, não no primeiro login.
RefreshTokenCookie.ResolverSameSite(
    app.Configuration[$"{AuthOptions.SectionName}:{nameof(AuthOptions.RefreshCookieSameSite)}"], app.Environment.IsProduction());

app.UseResponseCompression();

app.Use(async (context, next) =>
{
    // O id do cliente vai para log e volta no header: só até 64 caracteres [A-Za-z0-9-] (SEG-37).
    var correlationId = context.Request.Headers["X-Correlation-ID"].FirstOrDefault();
    if (!CorrelationIdValido(correlationId))
    {
        correlationId = Guid.NewGuid().ToString();
    }

    context.Items["CorrelationId"] = correlationId;
    context.Response.OnStarting(() =>
    {
        context.Response.Headers["X-Correlation-ID"] = correlationId;
        return Task.CompletedTask;
    });

    await next();
});

app.UseSerilogRequestLogging(options =>
{
    // R2-BE-44: o token do convite vai no caminho da URL e não pode ficar no log de requisições.
    options.GetMessageTemplateProperties = (httpContext, requestPath, elapsedMs, statusCode) =>
    [
        new Serilog.Events.LogEventProperty("RequestMethod", new Serilog.Events.ScalarValue(httpContext.Request.Method)),
        new Serilog.Events.LogEventProperty("RequestPath", new Serilog.Events.ScalarValue(CaminhoDeLog.Mascarar(requestPath))),
        new Serilog.Events.LogEventProperty("StatusCode", new Serilog.Events.ScalarValue(statusCode)),
        new Serilog.Events.LogEventProperty("Elapsed", new Serilog.Events.ScalarValue(elapsedMs))
    ];
    options.EnrichDiagnosticContext = (diagnosticContext, httpContext) =>
    {
        diagnosticContext.Set("RequestHost", httpContext.Request.Host.Value);
        diagnosticContext.Set("RequestScheme", httpContext.Request.Scheme);
        diagnosticContext.Set("CorrelationId", httpContext.Items["CorrelationId"]?.ToString() ?? string.Empty);

        if (httpContext.User.Identity?.IsAuthenticated == true)
        {
            var userId = httpContext.User.FindFirstValue(ClaimTypes.NameIdentifier)
                         ?? httpContext.User.FindFirstValue("sub");
            var workspaceId = httpContext.User.FindFirstValue("workspaceId") ?? httpContext.User.FindFirstValue("familiaId");

            if (userId is not null) diagnosticContext.Set("UserId", userId);
            if (workspaceId is not null) diagnosticContext.Set("TenantId", workspaceId);
            if (httpContext.User.FindFirstValue("api_key_id") is { } apiKeyId) diagnosticContext.Set("ApiKeyId", apiKeyId);
        }
    };
});

app.UseMiddleware<ExceptionHandlingMiddleware>();
app.UseCors(CorsOptions.PolicyName);

// Swagger UI (habilitado apenas em Development/Testing) injeta estilos inline; fora desses
// ambientes a API serve apenas JSON, então dispensamos 'unsafe-inline' em style-src.
var permiteEstiloInline = app.Environment.IsDevelopment() || app.Environment.IsEnvironment("Testing");
var styleSrc = permiteEstiloInline ? "style-src 'self' 'unsafe-inline'; " : "style-src 'self'; ";
var contentSecurityPolicy =
    "default-src 'self'; " +
    "script-src 'self' https://accounts.google.com/gsi/client; " +
    "frame-src https://accounts.google.com; " +
    "connect-src 'self' https://apis.google.com; " +
    styleSrc +
    "img-src 'self' data: https://lh3.googleusercontent.com;";

app.Use(async (context, next) =>
{
    context.Response.Headers.Append("X-Content-Type-Options", "nosniff");
    context.Response.Headers.Append("X-Frame-Options", "DENY");
    context.Response.Headers.Append("Referrer-Policy", "strict-origin-when-cross-origin");
    // Bloqueia acesso a recursos sensíveis do navegador que a aplicação não utiliza.
    context.Response.Headers.Append("Permissions-Policy",
        "geolocation=(), camera=(), microphone=(), payment=(), usb=(), interest-cohort=()");
    // CSP: a API só serve JSON (e o Swagger em desenvolvimento); Google Sign-In é o único terceiro.
    context.Response.Headers.Append("Content-Security-Policy", contentSecurityPolicy);
    await next();
});

if (app.Environment.IsDevelopment() || app.Environment.IsEnvironment("Testing"))
{
    app.UseSwagger();
    app.UseSwaggerUI();
}
else
{
    app.UseHttpsRedirection();
    // Um único Strict-Transport-Security (SEG-37): o UseHsts mais um Append manual duplicavam o header.
    app.UseHsts();
}

app.UseAuthentication();
if (!app.Environment.IsEnvironment("Testing"))
{
    app.UseRateLimiter();
}
app.UseAuthorization();
app.UseMiddleware<TenantLoggingMiddleware>();

app.MapHealthChecks("/health");
app.MapHealthChecks("/health/live", new Microsoft.AspNetCore.Diagnostics.HealthChecks.HealthCheckOptions
{
    Predicate = check => check.Tags.Contains("live")
});
app.MapHealthChecks("/health/ready", new Microsoft.AspNetCore.Diagnostics.HealthChecks.HealthCheckOptions
{
    Predicate = check => check.Tags.Contains("db")
});
app.MapHealthChecks("/health/infra", new Microsoft.AspNetCore.Diagnostics.HealthChecks.HealthCheckOptions
{
    Predicate = check => check.Tags.Contains("infra")
});
app.MapControllers();

app.Run();

static bool CorrelationIdValido(string? valor) =>
    !string.IsNullOrEmpty(valor)
    && valor.Length <= 64
    && valor.All(c => char.IsAsciiLetterOrDigit(c) || c == '-');

public partial class Program;



