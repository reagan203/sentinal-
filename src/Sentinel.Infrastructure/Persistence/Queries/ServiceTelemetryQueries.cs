using Microsoft.EntityFrameworkCore;
using Sentinel.Contracts;
using Sentinel.Domain;
using Sentinel.Infrastructure.Fakes;

namespace Sentinel.Infrastructure.Persistence.Queries;

/// <summary>
/// Service health and metric series through ITelemetryQuery (works on the fixture today, Prometheus after PL-08).
/// Values from the fixture adapter are labelled "simulated" (SRS 2.5).
/// </summary>
public sealed class ServiceTelemetryQueries(IDbContextFactory<SentinelDbContext> contexts, ITelemetryQuery telemetry, IClock clock)
{
    private static readonly TimeSpan HealthWindow = TimeSpan.FromSeconds(60);

    /// <summary>True when the telemetry adapter replays the fixture instead of reading Prometheus.</summary>
    public bool Simulated => telemetry is FixtureTelemetryQuery;

    /// <summary>"Now" for telemetry: the real clock, or the end of the fixture window when simulated.</summary>
    public DateTimeOffset Now => telemetry is FixtureTelemetryQuery fixture ? fixture.Coverage.To : clock.UtcNow - IngestLag;

    /// <summary>Telemetry guide section 7: query windows that end about 10 s in the past, so ingest has caught up.</summary>
    public static readonly TimeSpan IngestLag = TimeSpan.FromSeconds(10);

    public async Task<ServiceHealthDto> HealthAsync(Guid serviceId, string environment, CancellationToken ct)
    {
        var name = await ServiceNameAsync(serviceId, ct);
        var to = Now;
        var from = to - HealthWindow;
        var errorRate = await LatestAsync(name, MetricNames.ErrorRate, from, to, environment, ct);
        var p95 = await LatestAsync(name, MetricNames.P95LatencyMs, from, to, environment, ct);
        var pool = await LatestAsync(name, MetricNames.PoolUsagePct, from, to, environment, ct);
        var rate = await LatestAsync(name, MetricNames.RequestRate, from, to, environment, ct);
        return new(serviceId, environment, errorRate, p95, pool, rate, Classify(errorRate, p95, pool), Simulated, to);
    }

    public async Task<MetricSeriesDto> SeriesAsync(Guid serviceId, string metric, DateTimeOffset? from, DateTimeOffset? to, CancellationToken ct)
    {
        var name = await ServiceNameAsync(serviceId, ct);
        var end = to ?? Now;
        var start = from ?? end.AddMinutes(-30);
        var points = await telemetry.GetMetricSeriesAsync(name, metric, start, end, ct);
        return new(serviceId, metric, start, end, Simulated, points.Select(p => new MetricPointDto(p.Timestamp, p.Value, p.Labels)).ToList());
    }

    /// <summary>
    /// Critical when a detection rule would fire (FR-05: error rate > 10%, p95 > 2 s, pool > 90%); Healthy when the
    /// recovery bar of FR-18 holds (error rate &lt; 1%, pool &lt; 70%, p95 within 2 s); Degraded in between.
    /// </summary>
    public static HealthStatus Classify(double errorRate, double p95Ms, double poolPct)
    {
        if (errorRate > 0.10 || p95Ms > 2000 || poolPct > 90)
        {
            return HealthStatus.Critical;
        }

        return errorRate < 0.01 && poolPct < 70 ? HealthStatus.Healthy : HealthStatus.Degraded;
    }

    private async Task<double> LatestAsync(string service, string metric, DateTimeOffset from, DateTimeOffset to, string environment, CancellationToken ct)
    {
        try
        {
            // The real adapter can filter by deployment.environment; the contract method cannot (yet).
            var points = telemetry is Telemetry.PrometheusPostgresTelemetryQuery real
                ? await real.GetMetricSeriesAsync(service, metric, from, to, environment, ct)
                : await telemetry.GetMetricSeriesAsync(service, metric, from, to, ct);
            return points.Count == 0 ? 0 : points[^1].Value;
        }
        catch (TelemetryUnavailableException)
        {
            return 0;
        }
    }

    private async Task<string> ServiceNameAsync(Guid serviceId, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return await db.Services.Where(s => s.Id == serviceId).Select(s => s.Name).SingleOrDefaultAsync(ct)
            ?? throw new NotFoundException("Service", serviceId);
    }
}
