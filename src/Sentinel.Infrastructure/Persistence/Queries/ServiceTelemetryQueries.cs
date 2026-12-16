using Microsoft.EntityFrameworkCore;
using Sentinel.Contracts;
using Sentinel.Domain;
using Sentinel.Domain.Entities;
using Sentinel.Infrastructure.Fakes;

namespace Sentinel.Infrastructure.Persistence.Queries;

/// <summary>
/// Service health and metric series through ITelemetryQuery (Prometheus, or the fixture).
/// Values from the fixture adapter are labelled "simulated" (SRS 2.5).
/// </summary>
public sealed class ServiceTelemetryQueries(IDbContextFactory<SentinelDbContext> contexts, ITelemetryQuery telemetry, IClock clock)
{
    private static readonly TimeSpan HealthWindow = TimeSpan.FromSeconds(60);

    // FR-18: the bar a service must clear to count as recovered.
    private const double HealthyErrorRate = 0.01;
    private const double HealthyPoolPct = 70;

    /// <summary>A series without a start covers this long.</summary>
    private static readonly TimeSpan DefaultSeries = TimeSpan.FromMinutes(30);

    /// <summary>Environments measured at the same time; each is four Prometheus queries.</summary>
    private const int MaxParallel = 4;

    /// <summary>True when the telemetry adapter replays the fixture instead of reading Prometheus.</summary>
    public bool Simulated => telemetry is FixtureTelemetryQuery;

    /// <summary>"Now" for telemetry: the real clock, or the end of the fixture window when simulated.</summary>
    public DateTimeOffset Now => telemetry is FixtureTelemetryQuery fixture ? fixture.Coverage.To : clock.UtcNow - IngestLag;

    /// <summary>Telemetry guide section 7: query windows that end about 10 s in the past, so ingest has caught up.</summary>
    public static readonly TimeSpan IngestLag = TimeSpan.FromSeconds(10);

    public async Task<ServiceHealthDto> HealthAsync(Guid serviceId, string environment, CancellationToken ct)
    {
        var name = await ServiceNameAsync(serviceId, ct);
        var rules = await RulesAsync([serviceId], ct);
        return await MeasureAsync(serviceId, name, environment, rules[serviceId], ct);
    }

    /// <summary>The health of many environments, in the order given: one database query for all their rules, then the metrics in parallel.</summary>
    public async Task<IReadOnlyList<ServiceHealthDto>> HealthAsync(IReadOnlyList<(Guid ServiceId, string ServiceName, string Environment)> targets, CancellationToken ct)
    {
        var rules = await RulesAsync([.. targets.Select(t => t.ServiceId).Distinct()], ct);
        var result = new ServiceHealthDto[targets.Count];
        await Parallel.ForAsync(0, targets.Count, new ParallelOptions { MaxDegreeOfParallelism = MaxParallel, CancellationToken = ct }, async (i, token) =>
        {
            var (serviceId, name, environment) = targets[i];
            result[i] = await MeasureAsync(serviceId, name, environment, rules[serviceId], token);
        });
        return result;
    }

    private async Task<ServiceHealthDto> MeasureAsync(Guid serviceId, string name, string environment, IEnumerable<DetectionRule> rules, CancellationToken ct)
    {
        var to = Now;
        var from = to - HealthWindow;
        ServiceHealthDto Unknown() => new(serviceId, environment, 0, 0, 0, 0, HealthStatus.Unknown, Simulated, to);
        try
        {
            var readings = await Task.WhenAll(HealthMetrics.Select(metric => LatestAsync(name, metric, from, to, environment, ct)));
            var (errorRate, p95, pool, rate) = (readings[0], readings[1], readings[2], readings[3]);
            // One missing reading is normal (no requests means no error rate and no p95). None at all means nobody is reporting.
            if ((errorRate ?? p95 ?? pool ?? rate) is null)
            {
                return Unknown();
            }

            var status = Classify(errorRate ?? 0, p95 ?? 0, pool ?? 0, rules);
            return new(serviceId, environment, errorRate ?? 0, p95 ?? 0, pool ?? 0, rate ?? 0, status, Simulated, to);
        }
        catch (TelemetryUnavailableException)
        {
            return Unknown();
        }
    }

    public async Task<MetricSeriesDto> SeriesAsync(Guid serviceId, string metric, DateTimeOffset? from, DateTimeOffset? to, CancellationToken ct)
    {
        var name = await ServiceNameAsync(serviceId, ct);
        var end = to ?? Now;
        var start = from ?? end - DefaultSeries;
        var points = await telemetry.GetMetricSeriesAsync(name, metric, start, end, ct);
        return new(serviceId, metric, start, end, Simulated, points.Select(p => new MetricPointDto(p.Timestamp, p.Value, p.Labels)).ToList());
    }

    /// <summary>
    /// Critical when one of the service's enabled detection rules would fire (FR-05); Healthy when the recovery bar of
    /// FR-18 holds (error rate &lt; 1%, pool &lt; 70%); Degraded in between.
    /// </summary>
    public static HealthStatus Classify(double errorRate, double p95Ms, double poolPct, IEnumerable<DetectionRule> rules)
    {
        var firing = rules.Where(r => r.Enabled).Any(r => r.Kind switch
        {
            DetectionRuleKind.ErrorRate => errorRate > r.Threshold,
            DetectionRuleKind.LatencyP95 => p95Ms > r.Threshold,
            // The rule holds a ratio, the metric a percentage (the detector accepts either, so this does too).
            DetectionRuleKind.PoolUsage => poolPct > (r.Threshold <= 1 ? r.Threshold * 100 : r.Threshold),
            _ => false,
        });
        if (firing)
        {
            return HealthStatus.Critical;
        }

        return errorRate < HealthyErrorRate && poolPct < HealthyPoolPct ? HealthStatus.Healthy : HealthStatus.Degraded;
    }

    private static readonly string[] HealthMetrics = [MetricNames.ErrorRate, MetricNames.P95LatencyMs, MetricNames.PoolUsagePct, MetricNames.RequestRate];

    private async Task<ILookup<Guid, DetectionRule>> RulesAsync(Guid[] serviceIds, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return (await db.DetectionRules.AsNoTracking().Where(r => serviceIds.Contains(r.ServiceId) && r.Enabled).ToListAsync(ct)).ToLookup(r => r.ServiceId);
    }

    private async Task<double?> LatestAsync(string service, string metric, DateTimeOffset from, DateTimeOffset to, string environment, CancellationToken ct)
    {
        var points = await telemetry.GetMetricSeriesAsync(service, metric, from, to, environment, ct);
        return points.Count == 0 ? null : points[^1].Value;
    }

    private async Task<string> ServiceNameAsync(Guid serviceId, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return await db.Services.Where(s => s.Id == serviceId).Select(s => s.Name).SingleOrDefaultAsync(ct)
            ?? throw new NotFoundException("Service", serviceId);
    }
}
