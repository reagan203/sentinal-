using System.Text.Json;
using Microsoft.Extensions.Options;
using Sentinel.Contracts;

namespace Sentinel.Infrastructure.Fakes;

/// <summary>
/// ITelemetryQuery over fixtures/inc-1042/telemetry. Behaves like the real adapter: points inside the window,
/// ascending; log search case-insensitive with a 200 cap; unknown service returns empty.
/// </summary>
public sealed class FixtureTelemetryQuery : ITelemetryQuery
{
    private const int MaxLogs = 200;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly string _service;
    private readonly string _environment;
    private readonly Dictionary<string, List<(DateTimeOffset T, double V)>> _series;
    private readonly List<LogRecord> _logs;
    private readonly List<SpanRow> _spans;

    public FixtureTelemetryQuery(IOptions<FixtureOptions> options)
        : this(FixturePaths.Incident(options.Value))
    {
    }

    public FixtureTelemetryQuery(string incidentFixtureDir, TimeSpan shift = default)
    {
        var dir = Path.Combine(incidentFixtureDir, "telemetry");
        using var metrics = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "metrics.json")));
        _service = metrics.RootElement.GetProperty("service").GetString()!;
        _environment = metrics.RootElement.GetProperty("environment").GetString()!;
        _series = metrics.RootElement.GetProperty("series").EnumerateObject().ToDictionary(
            p => p.Name,
            p => p.Value.EnumerateArray()
                .Select(x => (x.GetProperty("timestamp").GetDateTimeOffset() + shift, x.GetProperty("value").GetDouble()))
                .OrderBy(x => x.Item1)
                .ToList());

        _logs = JsonSerializer.Deserialize<List<LogRow>>(File.ReadAllText(Path.Combine(dir, "logs.json")), Json)!
            .Select(l => new LogRecord(l.Timestamp + shift, l.ServiceName, l.Environment, l.Severity, l.Body, l.TraceId, l.SpanId,
                l.Attributes?.ToDictionary(a => a.Key, a => a.Value.ToString()) ?? []))
            .OrderBy(l => l.Timestamp)
            .ToList();

        _spans = JsonSerializer.Deserialize<List<SpanRow>>(File.ReadAllText(Path.Combine(dir, "spans.json")), Json)!
            .Select(s => s with { StartTime = s.StartTime + shift })
            .ToList();
    }

    /// <summary>Time range covered by the fixture's metric series.</summary>
    public (DateTimeOffset From, DateTimeOffset To) Coverage =>
        (_series.Values.Min(s => s[0].T), _series.Values.Max(s => s[^1].T));

    public Task<IReadOnlyList<MetricPoint>> GetMetricSeriesAsync(string service, string metric, DateTimeOffset from, DateTimeOffset to, CancellationToken ct)
    {
        if (!MetricNames.All.Contains(metric))
        {
            throw new ArgumentException($"Unknown metric '{metric}'. Valid: {string.Join(", ", MetricNames.All)}.", nameof(metric));
        }

        if (!IsKnown(service) || !_series.TryGetValue(metric, out var points))
        {
            return Task.FromResult<IReadOnlyList<MetricPoint>>([]);
        }

        var labels = new Dictionary<string, string>
        {
            [MetricNames.Labels.ServiceName] = _service,
            [MetricNames.Labels.DeploymentEnvironment] = _environment,
        };
        IReadOnlyList<MetricPoint> result = points
            .Where(p => p.T >= from && p.T <= to)
            .Select(p => new MetricPoint(p.T, p.V, labels))
            .ToList();
        return Task.FromResult(result);
    }

    public Task<IReadOnlyList<LogRecord>> SearchLogsAsync(string service, string? text, DateTimeOffset from, DateTimeOffset to, int limit, CancellationToken ct)
    {
        if (!IsKnown(service) || limit <= 0)
        {
            return Task.FromResult<IReadOnlyList<LogRecord>>([]);
        }

        IReadOnlyList<LogRecord> result = _logs
            .Where(l => l.Timestamp >= from && l.Timestamp <= to)
            .Where(l => string.IsNullOrEmpty(text) || l.Body.Contains(text, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(l => l.Timestamp)
            .Take(Math.Min(limit, MaxLogs))
            .OrderBy(l => l.Timestamp)
            .ToList();
        return Task.FromResult(result);
    }

    public Task<IReadOnlyList<TraceSummary>> GetSlowTracesAsync(string service, DateTimeOffset from, DateTimeOffset to, int limit, CancellationToken ct)
    {
        if (!IsKnown(service) || limit <= 0)
        {
            return Task.FromResult<IReadOnlyList<TraceSummary>>([]);
        }

        IReadOnlyList<TraceSummary> result = _spans
            .GroupBy(s => s.TraceId)
            .Select(g => (Root: g.FirstOrDefault(s => s.ParentSpanId is null), Spans: g.ToList()))
            .Where(x => x.Root is not null && x.Root.StartTime >= from && x.Root.StartTime <= to)
            .Select(x =>
            {
                var slowest = x.Spans.Where(s => s.ParentSpanId is not null).MaxBy(s => s.DurationMs) ?? x.Root!;
                return new TraceSummary(x.Root!.TraceId, x.Root.Name, x.Root.DurationMs, x.Root.Status, slowest.Name, slowest.DurationMs, x.Root.StartTime);
            })
            .OrderByDescending(t => t.DurationMs)
            .Take(limit)
            .ToList();
        return Task.FromResult(result);
    }

    private bool IsKnown(string service) => string.Equals(service, _service, StringComparison.OrdinalIgnoreCase);

    private sealed record LogRow(
        DateTimeOffset Timestamp,
        string ServiceName,
        string Environment,
        string Severity,
        string Body,
        string? TraceId,
        string? SpanId,
        Dictionary<string, JsonElement>? Attributes);

    private sealed record SpanRow(
        string TraceId,
        string SpanId,
        string? ParentSpanId,
        string ServiceName,
        string Name,
        DateTimeOffset StartTime,
        double DurationMs,
        string Status);
}
