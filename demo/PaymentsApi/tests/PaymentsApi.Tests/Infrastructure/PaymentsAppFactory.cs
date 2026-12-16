using System.Diagnostics;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry;
using OpenTelemetry.Logs;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;
using PaymentsApi.Telemetry;

namespace PaymentsApi.Tests.Infrastructure;

/// <summary>
/// The real app in memory, with its settings and in-memory OpenTelemetry exporters so tests can read the
/// spans, metrics and logs it would send to the collector.
/// </summary>
public sealed class PaymentsAppFactory(string connectionString, IReadOnlyDictionary<string, string?>? settings = null)
    : WebApplicationFactory<Program>
{
    public List<Activity> Spans { get; } = [];

    public List<Metric> Metrics { get; } = [];

    public List<LogRecord> Logs { get; } = [];

    public PoolSnapshot Pool => Services.GetRequiredService<PoolMonitor>().Read();

    /// <summary>Pushes buffered telemetry into the in-memory lists.</summary>
    public void Flush()
    {
        Services.GetRequiredService<TracerProvider>().ForceFlush();
        Services.GetRequiredService<MeterProvider>().ForceFlush();
        Services.GetRequiredService<LoggerProvider>().ForceFlush();
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:Payments", connectionString);
        builder.UseSetting("PAYMENTS_STARTUP_DB_WAIT_SECONDS", "5");
        // Tests say when they want the leak; the default is on while a demo rehearsal is shipped (bug.patch).
        builder.UseSetting("PAYMENTS_LEAK_CONNECTIONS", "false");
        foreach (var (key, value) in settings ?? new Dictionary<string, string?>())
        {
            builder.UseSetting(key, value);
        }

        builder.ConfigureServices(services =>
        {
            services.ConfigureOpenTelemetryTracerProvider(tracing => tracing.AddInMemoryExporter(Spans));
            services.ConfigureOpenTelemetryMeterProvider(metrics => metrics.AddInMemoryExporter(Metrics));
            services.ConfigureOpenTelemetryLoggerProvider(logging => logging.AddInMemoryExporter(Logs));
        });
    }
}
