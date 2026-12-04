using System.Globalization;
using System.Text;
using System.Text.Json;
using Sentinel.Contracts;
using Sentinel.Domain.Entities;

namespace Sentinel.ContractTests.Telemetry;

/// <summary>
/// Turns fixtures/inc-1042/telemetry into raw Prometheus samples (OpenMetrics, for promtool backfill) and
/// TelemetryLogs / TelemetrySpans rows, all shifted by the same amount so the series ends just before "now".
/// </summary>
public static class PrometheusSeed
{
    /// <summary>Scrape interval the raw samples are written at (deploy/prometheus.yml scrapes every 5 s, deep-end T1).</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(5);

    /// <summary>Histogram bucket bounds in seconds (the PaymentsApi's OpenTelemetry defaults trimmed to 10 s).</summary>
    public static readonly double[] Buckets = [0.05, 0.1, 0.25, 0.5, 1, 2.5, 5, 10];

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public sealed record Fixture(string Service, string Environment, Dictionary<string, List<(DateTimeOffset T, double V)>> Series)
    {
        public DateTimeOffset From => Series.Values.Min(s => s[0].T);

        public DateTimeOffset To => Series.Values.Max(s => s[^1].T);
    }

    public static Fixture LoadMetrics(string incidentDir)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(incidentDir, "telemetry", "metrics.json")));
        var root = doc.RootElement;
        return new(
            root.GetProperty("service").GetString()!,
            root.GetProperty("environment").GetString()!,
            root.GetProperty("series").EnumerateObject().ToDictionary(
                p => p.Name,
                p => p.Value.EnumerateArray()
                    .Select(x => (x.GetProperty("timestamp").GetDateTimeOffset(), x.GetProperty("value").GetDouble()))
                    .OrderBy(x => x.Item1)
                    .ToList()));
    }

    /// <summary>
    /// OpenMetrics text: pool gauges as they are, and request counters / histogram buckets integrated from the
    /// fixture's request_rate, error_rate and p95 so the PromQL in PromQlBuilder gives back similar values.
    /// </summary>
    public static string ToOpenMetrics(Fixture f, TimeSpan shift)
    {
        var labels = $"{MetricNames.Labels.ServiceName}=\"{f.Service}\",{MetricNames.Labels.DeploymentEnvironment}=\"{f.Environment}\",{MetricNames.Labels.ServiceVersion}=\"1.4.2\"";
        var ticks = new List<DateTimeOffset>();
        for (var t = f.From; t <= f.To; t += Interval)
        {
            ticks.Add(t);
        }

        double At(string metric, DateTimeOffset t) => f.Series[metric].Last(p => p.T <= t).V;
        var sb = new StringBuilder();

        void Gauge(string name, string metric)
        {
            sb.Append("# TYPE ").Append(name).Append(" gauge\n");
            foreach (var t in ticks)
            {
                Sample(sb, name, labels, At(metric, t), t + shift);
            }
        }

        Gauge(MetricNames.Prometheus.PoolConnectionsInUse, MetricNames.PoolInUse);
        Gauge(MetricNames.Prometheus.PoolConnectionsMax, MetricNames.PoolMax);

        // Per tick: requests = rate * 5 s, split into 200 and 500 by error_rate; every request of the tick lands in the
        // smallest bucket that holds that tick's p95 (or +Inf above 10 s, which is what makes p95 "saturated").
        var statuses = new[] { "200", "500" };
        var counts = statuses.ToDictionary(s => s, _ => new List<double>());
        var buckets = statuses.ToDictionary(s => s, _ => Buckets.Select(_ => new List<double>()).ToArray());
        var totals = statuses.ToDictionary(s => s, _ => 0.0);
        var bucketTotals = statuses.ToDictionary(s => s, _ => new double[Buckets.Length]);
        foreach (var t in ticks)
        {
            var requests = At(MetricNames.RequestRate, t) * Interval.TotalSeconds;
            var errors = requests * At(MetricNames.ErrorRate, t);
            var p95Seconds = At(MetricNames.P95LatencyMs, t) / 1000;
            foreach (var status in statuses)
            {
                var n = status == "500" ? errors : requests - errors;
                totals[status] += n;
                counts[status].Add(totals[status]);
                for (var i = 0; i < Buckets.Length; i++)
                {
                    if (p95Seconds <= Buckets[i])
                    {
                        bucketTotals[status][i] += n;
                    }

                    buckets[status][i].Add(bucketTotals[status][i]);
                }
            }
        }

        sb.Append("# TYPE ").Append(MetricNames.Prometheus.RequestDurationCount).Append(" counter\n");
        foreach (var status in statuses)
        {
            for (var k = 0; k < ticks.Count; k++)
            {
                Sample(sb, MetricNames.Prometheus.RequestDurationCount, $"{labels},{MetricNames.Labels.StatusCode}=\"{status}\"", counts[status][k], ticks[k] + shift);
            }
        }

        sb.Append("# TYPE ").Append(MetricNames.Prometheus.RequestDurationBucket).Append(" counter\n");
        foreach (var status in statuses)
        {
            for (var i = 0; i <= Buckets.Length; i++)
            {
                var le = i == Buckets.Length ? "+Inf" : Buckets[i].ToString(CultureInfo.InvariantCulture);
                for (var k = 0; k < ticks.Count; k++)
                {
                    var value = i == Buckets.Length ? counts[status][k] : buckets[status][i][k];
                    Sample(sb, MetricNames.Prometheus.RequestDurationBucket, $"{labels},{MetricNames.Labels.StatusCode}=\"{status}\",le=\"{le}\"", value, ticks[k] + shift);
                }
            }
        }

        sb.Append("# EOF\n");
        return sb.ToString();
    }

    public static List<TelemetryLog> Logs(string incidentDir, TimeSpan shift) =>
        JsonSerializer.Deserialize<List<LogRow>>(File.ReadAllText(Path.Combine(incidentDir, "telemetry", "logs.json")), Json)!
            .Select(l => new TelemetryLog
            {
                ServiceName = l.ServiceName, Environment = l.Environment, Timestamp = l.Timestamp + shift, Severity = l.Severity,
                Body = l.Body, TraceId = l.TraceId, SpanId = l.SpanId, Attributes = l.Attributes?.GetRawText() ?? "{}",
            })
            .ToList();

    public static List<TelemetrySpan> Spans(string incidentDir, TimeSpan shift) =>
        JsonSerializer.Deserialize<List<SpanRow>>(File.ReadAllText(Path.Combine(incidentDir, "telemetry", "spans.json")), Json)!
            .Select(s => new TelemetrySpan
            {
                TraceId = s.TraceId, SpanId = s.SpanId, ParentSpanId = s.ParentSpanId, ServiceName = s.ServiceName, Name = s.Name,
                StartTime = s.StartTime + shift, DurationMs = s.DurationMs, Status = s.Status, Attributes = s.Attributes?.GetRawText() ?? "{}",
            })
            .ToList();

    private static void Sample(StringBuilder sb, string name, string labels, double value, DateTimeOffset at) =>
        sb.Append(name).Append('{').Append(labels).Append("} ")
            .Append(value.ToString("R", CultureInfo.InvariantCulture)).Append(' ')
            .Append((at.ToUnixTimeMilliseconds() / 1000.0).ToString("0.###", CultureInfo.InvariantCulture)).Append('\n');

    private sealed record LogRow(DateTimeOffset Timestamp, string ServiceName, string Environment, string Severity, string Body, string? TraceId, string? SpanId, JsonElement? Attributes);

    private sealed record SpanRow(string TraceId, string SpanId, string? ParentSpanId, string ServiceName, string Name, DateTimeOffset StartTime, double DurationMs, string Status, JsonElement? Attributes);
}
