using System.Diagnostics;
using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace ControleFinanceiro.Api.Configuration;

public class ObservabilityOptions
{
    public const string SectionName = "Observability";
    
    public string ServiceName { get; set; } = "ControleFinanceiro.Api";
    public string ServiceVersion { get; set; } = "1.0.0";
    /// <summary>Vazio por padrão: o exportador OTLP só é ligado quando um coletor é configurado (ARQ-18).</summary>
    public string OtlpEndpoint { get; set; } = string.Empty;
    public bool UseConsoleExporter { get; set; }

    public bool ExportaOtlp => Uri.TryCreate(OtlpEndpoint, UriKind.Absolute, out _);
}

public static class ObservabilityExtensions
{
    private static readonly ActivitySource ActivitySource = new(
        Assembly.GetExecutingAssembly().GetName().Name ?? "ControleFinanceiro.Api",
        Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "1.0.0");

    public static ActivitySource GetActivitySource() => ActivitySource;

    public static IServiceCollection AddObservability(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        var options = configuration.GetSection(ObservabilityOptions.SectionName)
            .Get<ObservabilityOptions>() ?? new ObservabilityOptions();

        services.AddOpenTelemetry()
            .ConfigureResource(rb => rb.AddService(
                serviceName: options.ServiceName, 
                serviceVersion: options.ServiceVersion))
            .WithTracing(tracing =>
            {
                tracing.AddSource(ActivitySource.Name);
                tracing.AddAspNetCoreInstrumentation(options =>
                {
                    options.RecordException = true;
                    options.EnrichWithHttpRequest = (activity, request) =>
                    {
                        activity.SetTag("http.request.body_size", request.ContentLength);
                        activity.SetTag("http.request.method", request.Method);
                        // Sem url.query: a query string pode carregar dados do usuário (ARQ-18).
                        activity.SetTag("url.path", request.Path);
                    };
                })
                .AddHttpClientInstrumentation(options =>
                {
                    options.RecordException = true;
                    options.EnrichWithHttpRequestMessage = (activity, request) =>
                    {
                        activity.SetTag("http.request.method", request.Method?.Method);
                        activity.SetTag("url.full", request.RequestUri?.GetLeftPart(UriPartial.Path));
                    };
                });

                if (options.UseConsoleExporter)
                {
                    tracing.AddConsoleExporter();
                }

                if (options.ExportaOtlp)
                {
                    tracing.AddOtlpExporter(otlpOptions =>
                    {
                        otlpOptions.Endpoint = new Uri(options.OtlpEndpoint);
                    });
                }
            })
            .WithMetrics(metrics =>
            {
                metrics.AddAspNetCoreInstrumentation();

                metrics.AddMeter("Microsoft.AspNetCore.Hosting");
                metrics.AddMeter("Microsoft.AspNetCore.Server.Kestrel");

                if (options.UseConsoleExporter)
                {
                    metrics.AddConsoleExporter();
                }

                if (options.ExportaOtlp)
                {
                    metrics.AddOtlpExporter(otlpOptions =>
                    {
                        otlpOptions.Endpoint = new Uri(options.OtlpEndpoint);
                    });
                }
            });

        return services;
    }

    public static Activity? StartActivity(string name, ActivityKind kind = ActivityKind.Internal)
    {
        return ActivitySource.StartActivity(name, kind);
    }
}