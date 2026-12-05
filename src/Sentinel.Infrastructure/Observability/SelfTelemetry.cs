using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry;
using OpenTelemetry.Exporter;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace Sentinel.Infrastructure.Observability;

/// <summary>
/// PL-02 slice D: Sentinel watches itself. Traces and metrics (never logs) go over OTLP to the Collector, which sends
/// metrics to Prometheus and drops sentinel-* spans before Sentinel's own ingest (no feedback loop, PL-07).
/// Off unless OTEL_EXPORTER_OTLP_ENDPOINT (or Sentinel:Observability:OtlpEndpoint) is set, so tests and plain
/// `dotnet run` export nothing.
/// </summary>
public static class SelfTelemetry
{
    public static IServiceCollection AddSentinelSelfTelemetry(this IServiceCollection services, IConfiguration configuration, string serviceName, bool aspNetCore)
    {
        var endpoint = configuration["OTEL_EXPORTER_OTLP_ENDPOINT"] ?? configuration["Sentinel:Observability:OtlpEndpoint"];
        if (string.IsNullOrWhiteSpace(endpoint) || !Uri.TryCreate(endpoint, UriKind.Absolute, out var baseUri))
        {
            return services;
        }

        var environment = configuration["SENTINEL_ENVIRONMENT"] ?? configuration["DOTNET_ENVIRONMENT"] ?? "local";
        services.AddOpenTelemetry()
            .ConfigureResource(r => r.AddService(serviceName, serviceVersion: typeof(SelfTelemetry).Assembly.GetName().Version?.ToString())
                .AddAttributes([new("deployment.environment", environment.ToLowerInvariant())]))
            .WithTracing(t =>
            {
                if (aspNetCore)
                {
                    t.AddAspNetCoreInstrumentation(o => o.Filter = ctx => !ctx.Request.Path.StartsWithSegments("/health"));
                }

                t.AddHttpClientInstrumentation()
                    .AddSource("Npgsql", "Sentinel.Worker", "Sentinel.Api")
                    .AddOtlpExporter(o => Configure(o, baseUri, "v1/traces"));
            })
            .WithMetrics(m =>
            {
                if (aspNetCore)
                {
                    m.AddAspNetCoreInstrumentation();
                }

                m.AddHttpClientInstrumentation()
                    .AddMeter(PlatformMetrics.MeterName)
                    .AddView("http.server.request.duration", new ExplicitBucketHistogramConfiguration
                    {
                        Boundaries = [0.005, 0.01, 0.025, 0.05, 0.1, 0.25, 0.5, 1, 2.5, 5, 10],
                    })
                    .AddOtlpExporter((o, reader) =>
                    {
                        Configure(o, baseUri, "v1/metrics");
                        reader.PeriodicExportingMetricReaderOptions.ExportIntervalMilliseconds = 5000;
                    });
            });
        return services;
    }

    private static void Configure(OtlpExporterOptions o, Uri baseUri, string path)
    {
        o.Protocol = OtlpExportProtocol.HttpProtobuf;
        o.Endpoint = new Uri(baseUri, path);
    }
}
