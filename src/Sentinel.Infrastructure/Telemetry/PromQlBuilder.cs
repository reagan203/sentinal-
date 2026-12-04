using System.Globalization;
using System.Text;
using Sentinel.Contracts;

namespace Sentinel.Infrastructure.Telemetry;

/// <summary>
/// Logical metric name to PromQL (PL-08). Pure, so every query Sentinel runs is pinned by unit tests (PL-T19).
/// Always filtered by service_name, and by deployment_environment when given (labels exist because of deep-end T2).
/// </summary>
public static class PromQlBuilder
{
    /// <summary>Range for detection-style series (FR-05 evaluates 30 s windows).</summary>
    public static readonly TimeSpan DetectionWindow = TimeSpan.FromSeconds(30);

    /// <summary>Range for chart series.</summary>
    public static readonly TimeSpan ChartWindow = TimeSpan.FromMinutes(1);

    private const string Count = MetricNames.Prometheus.RequestDurationCount;
    private const string Bucket = MetricNames.Prometheus.RequestDurationBucket;
    private const string InUse = MetricNames.Prometheus.PoolConnectionsInUse;
    private const string Max = MetricNames.Prometheus.PoolConnectionsMax;

    /// <param name="metric">Logical name from <see cref="MetricNames"/>.</param>
    /// <param name="service">service.name.</param>
    /// <param name="environment">Optional deployment.environment.</param>
    /// <param name="window">Rate window; defaults to <see cref="DetectionWindow"/>.</param>
    /// <param name="byVersion">Group by service_version for before/after comparisons (deep-end T7).</param>
    public static string Build(string metric, string service, string? environment = null, TimeSpan? window = null, bool byVersion = false)
    {
        var w = Duration(window ?? DetectionWindow);
        var sel = Selector(service, environment);
        var sum = byVersion ? $"sum by ({MetricNames.Labels.ServiceVersion})" : "sum";
        var errors = Selector(service, environment, $"{MetricNames.Labels.StatusCode}=~\"5..\"");
        return metric switch
        {
            MetricNames.ErrorRate =>
                $"{sum}(rate({Count}{errors}[{w}])) / clamp_min({sum}(rate({Count}{sel}[{w}])), 1e-9)",
            MetricNames.RequestRate => $"{sum}(rate({Count}{sel}[{w}]))",
            MetricNames.RequestCount => $"{sum}(increase({Count}{sel}[{w}]))",
            MetricNames.P95LatencyMs => byVersion
                ? $"1000 * histogram_quantile(0.95, sum by (le, {MetricNames.Labels.ServiceVersion}) (rate({Bucket}{sel}[{w}])))"
                : $"1000 * histogram_quantile(0.95, sum by (le) (rate({Bucket}{sel}[{w}])))",
            MetricNames.PoolInUse => $"{sum}({InUse}{sel})",
            MetricNames.PoolMax => $"{sum}({Max}{sel})",
            MetricNames.PoolUsagePct => $"100 * {sum}({InUse}{sel}) / clamp_min({sum}({Max}{sel}), 1)",
            // Deep-end T6: 1 when the app sent no requests for a minute. Prometheus's own `up` only says the
            // Collector is scraped, not that the app is alive.
            MetricNames.TrafficAbsent => $"absent_over_time({Count}{sel}[1m])",
            _ => throw new ArgumentException($"Unknown metric '{metric}'. Valid: {string.Join(", ", MetricNames.All)}.", nameof(metric)),
        };
    }

    /// <summary>Le values of the request duration histogram, to detect a saturated p95 (deep-end T3).</summary>
    public static string BucketBoundaries(string service, string? environment = null) =>
        $"count by (le) ({Bucket}{Selector(service, environment)})";

    /// <summary>{service_name="...",deployment_environment="...",extra}.</summary>
    public static string Selector(string service, string? environment, string? extra = null)
    {
        var parts = new List<string> { $"{MetricNames.Labels.ServiceName}=\"{Escape(service)}\"" };
        if (!string.IsNullOrEmpty(environment))
        {
            parts.Add($"{MetricNames.Labels.DeploymentEnvironment}=\"{Escape(environment)}\"");
        }

        if (extra is not null)
        {
            parts.Add(extra);
        }

        return "{" + string.Join(",", parts) + "}";
    }

    /// <summary>PromQL string literal escaping: backslash, double quote, newline.</summary>
    public static string Escape(string value)
    {
        var sb = new StringBuilder(value.Length);
        foreach (var c in value)
        {
            sb.Append(c switch
            {
                '\\' => "\\\\",
                '"' => "\\\"",
                '\n' => "\\n",
                _ => c.ToString(),
            });
        }

        return sb.ToString();
    }

    /// <summary>Prometheus duration: 30s, 1m, 5m, 90s.</summary>
    public static string Duration(TimeSpan span)
    {
        var seconds = (long)Math.Max(1, Math.Round(span.TotalSeconds));
        return seconds % 60 == 0 ? (seconds / 60).ToString(CultureInfo.InvariantCulture) + "m" : seconds.ToString(CultureInfo.InvariantCulture) + "s";
    }

    /// <summary>query_range step: max(5 s, window / 120), so a chart has at most ~120 points.</summary>
    public static TimeSpan Step(DateTimeOffset from, DateTimeOffset to)
    {
        var step = TimeSpan.FromTicks(Math.Max(0, (to - from).Ticks) / 120);
        return step < TimeSpan.FromSeconds(5) ? TimeSpan.FromSeconds(5) : TimeSpan.FromSeconds(Math.Ceiling(step.TotalSeconds));
    }
}
