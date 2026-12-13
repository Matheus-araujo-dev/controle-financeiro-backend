using Serilog;
using Serilog.Events;
using Serilog.Formatting.Compact;

namespace ControleFinanceiro.Api.Logging;

/// <summary>
/// Monta o logger a partir da seção "Serilog" da configuração (ARQ-09): o nível mínimo vem
/// do ambiente (Information em produção, Debug só em desenvolvimento) em vez de ficar fixo em
/// código. Fora de Development o console sai em JSON compacto (o que a hospedagem coleta) e não
/// há sink de arquivo: o disco do container é efêmero.
/// </summary>
public static class SerilogConfiguracao
{
    private const string TemplateTexto = "[{Timestamp:HH:mm:ss} {Level:u3}] {Message:lj}{NewLine}{Exception}";

    public static LoggerConfiguration Configurar(
        LoggerConfiguration logger,
        IConfiguration configuration,
        IHostEnvironment environment)
    {
        logger
            .MinimumLevel.Is(environment.IsDevelopment() ? LogEventLevel.Debug : LogEventLevel.Information)
            .MinimumLevel.Override("Microsoft", LogEventLevel.Warning)
            .MinimumLevel.Override("Microsoft.EntityFrameworkCore", LogEventLevel.Warning)
            .ReadFrom.Configuration(configuration)
            .Enrich.FromLogContext()
            .Enrich.WithProperty("Application", "ControleFinanceiro.Api")
            .Enrich.With<SensitiveDataEnricher>();

        if (environment.IsDevelopment())
        {
            logger
                .WriteTo.Console(outputTemplate: TemplateTexto)
                .WriteTo.File(
                    new CompactJsonFormatter(),
                    path: "logs/app-.log",
                    rollingInterval: RollingInterval.Day,
                    retainedFileCountLimit: 7,
                    fileSizeLimitBytes: 10 * 1024 * 1024,
                    rollOnFileSizeLimit: true);
        }
        else
        {
            logger.WriteTo.Console(new RenderedCompactJsonFormatter());
        }

        return logger;
    }
}
