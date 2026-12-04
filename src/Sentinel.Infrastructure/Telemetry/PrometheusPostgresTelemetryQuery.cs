using System.Data.Common;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Npgsql;
using Sentinel.Contracts;
using Sentinel.Infrastructure.Persistence;

namespace Sentinel.Infrastructure.Telemetry;

/// <summary>Options for the real telemetry adapter (Sentinel:Prometheus).</summary>
public sealed class TelemetryQueryOptions
{
    /// <summary>
    /// deployment.environment applied to metric queries when the caller does not name one. ITelemetryQuery has no
    /// environment parameter yet, so set this per host (production for the demo); empty = all environments.
    /// </summary>
    public string? DefaultEnvironment { get; set; }
}

/// <summary>
/// The real ITelemetryQuery (PL-08): metrics from Prometheus through <see cref="PromQlBuilder"/>, logs and traces
/// from the TelemetryLogs / TelemetrySpans tables written by OTLP ingest (PL-07).
/// </summary>
public sealed class PrometheusPostgresTelemetryQuery(
    PrometheusClient prometheus,
    IDbContextFactory<SentinelDbContext> contexts,
    IOptions<TelemetryQueryOptions> options) : ITelemetryQuery
{
    public const int MaxLogs = 200;

    /// <summary>Saturated p95 tolerance: histogram_quantile returns exactly the bucket bound, allow float noise.</summary>
    private const double SaturationEpsilonMs = 0.001;

    public Task<IReadOnlyList<MetricPoint>> GetMetricSeriesAsync(string service, string metric, DateTimeOffset from, DateTimeOffset to, CancellationToken ct) =>
        GetMetricSeriesAsync(service, metric, from, to, options.Value.DefaultEnvironment, ct);

    /// <summary>Same as the contract method, with an explicit deployment.environment filter.</summary>
    public async Task<IReadOnlyList<MetricPoint>> GetMetricSeriesAsync(
        string service, string metric, DateTimeOffset from, DateTimeOffset to, string? environment, CancellationToken ct)
    {
        var query = PromQlBuilder.Build(metric, service, environment); // throws ArgumentException for unknown names
        if (to < from)
        {
            return [];
        }

        var step = PromQlBuilder.Step(from, to);
        var series = await prometheus.QueryRangeAsync(query, from, to, step, ct);
        var points = Flatten(series, service, environment, from, to);

        if (metric == MetricNames.TrafficAbsent)
        {
            points = FillPresent(points, service, environment, from, to, step);
        }
        else if (metric == MetricNames.P95LatencyMs && points.Count > 0)
        {
            points = await MarkSaturatedAsync(points, service, environment, to, ct);
        }

        return points;
    }

    /// <summary>
    /// Deep-end T7: the metric grouped by service_version, for before/after-deploy comparisons. Key = version
    /// ("unknown" when the label is missing).
    /// </summary>
    public async Task<IReadOnlyDictionary<string, IReadOnlyList<MetricPoint>>> GetMetricSeriesByVersionAsync(
        string service, string metric, DateTimeOffset from, DateTimeOffset to, string? environment, CancellationToken ct)
    {
        var query = PromQlBuilder.Build(metric, service, environment, byVersion: true);
        var series = await prometheus.QueryRangeAsync(query, from, to, PromQlBuilder.Step(from, to), ct);
        return series
            .GroupBy(s => s.Labels.GetValueOrDefault(MetricNames.Labels.ServiceVersion) ?? "unknown")
            .ToDictionary(g => g.Key, g => (IReadOnlyList<MetricPoint>)Flatten(g.ToList(), service, environment, from, to));
    }

    public async Task<IReadOnlyList<LogRecord>> SearchLogsAsync(string service, string? text, DateTimeOffset from, DateTimeOffset to, int limit, CancellationToken ct)
    {
        if (limit <= 0 || to < from)
        {
            return [];
        }

        var take = Math.Min(limit, MaxLogs);
        var filter = string.IsNullOrWhiteSpace(text)
            ? string.Empty
            : """ AND ("BodyTsv" @@ websearch_to_tsquery('simple', @text) OR "Body" ILIKE '%' || @pattern || '%' ESCAPE '\')""";
        var sql = $"""
            SELECT "Timestamp", "ServiceName", "Environment", "Severity", "Body", "TraceId", "SpanId", "Attributes"::text
            FROM "TelemetryLogs"
            WHERE "ServiceName" = @service AND "Timestamp" >= @from AND "Timestamp" <= @to{filter}
            ORDER BY "Timestamp" DESC, "Id" DESC
            LIMIT @limit
            """;

        var rows = await QueryAsync(sql, cmd =>
        {
            cmd.Parameters.AddWithValue("service", service);
            cmd.Parameters.AddWithValue("from", from.ToUniversalTime());
            cmd.Parameters.AddWithValue("to", to.ToUniversalTime());
            cmd.Parameters.AddWithValue("limit", take);
            if (!string.IsNullOrWhiteSpace(text))
            {
                cmd.Parameters.AddWithValue("text", text);
                cmd.Parameters.AddWithValue("pattern", EscapeLike(text));
            }
        }, r => new LogRecord(
            r.GetFieldValue<DateTimeOffset>(0),
            r.GetString(1),
            r.GetString(2),
            r.GetString(3),
            r.GetString(4),
            r.IsDBNull(5) ? null : r.GetString(5),
            r.IsDBNull(6) ? null : r.GetString(6),
            ParseAttributes(r.GetString(7))), ct);

        rows.Reverse(); // newest N kept, returned ascending
        return rows;
    }

    public async Task<IReadOnlyList<TraceSummary>> GetSlowTracesAsync(string service, DateTimeOffset from, DateTimeOffset to, int limit, CancellationToken ct)
    {
        if (limit <= 0 || to < from)
        {
            return [];
        }

        // One root per trace (ParentSpanId null); slowest child by LATERAL, falling back to the root itself.
        const string sql = """
            SELECT r."TraceId", r."Name", r."DurationMs", r."Status", coalesce(c."Name", r."Name"), coalesce(c."DurationMs", r."DurationMs"), r."StartTime"
            FROM "TelemetrySpans" r
            LEFT JOIN LATERAL (
                SELECT s."Name", s."DurationMs"
                FROM "TelemetrySpans" s
                WHERE s."TraceId" = r."TraceId" AND s."ParentSpanId" IS NOT NULL
                ORDER BY s."DurationMs" DESC, s."Id"
                LIMIT 1
            ) c ON true
            WHERE r."ServiceName" = @service AND r."ParentSpanId" IS NULL AND r."StartTime" >= @from AND r."StartTime" <= @to
            ORDER BY r."DurationMs" DESC, r."StartTime" DESC
            LIMIT @limit
            """;

        return await QueryAsync(sql, cmd =>
        {
            cmd.Parameters.AddWithValue("service", service);
            cmd.Parameters.AddWithValue("from", from.ToUniversalTime());
            cmd.Parameters.AddWithValue("to", to.ToUniversalTime());
            cmd.Parameters.AddWithValue("limit", limit);
        }, r => new TraceSummary(
            r.GetString(0),
            r.GetString(1),
            r.GetDouble(2),
            r.GetString(3),
            r.GetString(4),
            r.GetDouble(5),
            r.GetFieldValue<DateTimeOffset>(6)), ct);
    }

    /// <summary>`%`, `_` and `\` in user text match literally in ILIKE.</summary>
    public static string EscapeLike(string text) =>
        text.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal);

    private async Task<List<T>> QueryAsync<T>(string sql, Action<NpgsqlCommand> bind, Func<DbDataReader, T> map, CancellationToken ct)
    {
        try
        {
            await using var db = await contexts.CreateDbContextAsync(ct);
            var connection = (NpgsqlConnection)db.Database.GetDbConnection();
            await connection.OpenAsync(ct);
            await using var cmd = new NpgsqlCommand(sql, connection);
            bind(cmd);
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            var list = new List<T>();
            while (await reader.ReadAsync(ct))
            {
                list.Add(map(reader));
            }

            return list;
        }
        catch (Exception ex) when (ex is NpgsqlException { IsTransient: true } or TimeoutException or System.Net.Sockets.SocketException)
        {
            throw new TelemetryUnavailableException("The telemetry database is unreachable.", ex);
        }
    }

    private static List<MetricPoint> Flatten(IReadOnlyList<PromSeries> series, string service, string? environment, DateTimeOffset from, DateTimeOffset to)
    {
        var points = new List<MetricPoint>();
        foreach (var s in series)
        {
            var labels = new Dictionary<string, string>(s.Labels) { [MetricNames.Labels.ServiceName] = service };
            if (!string.IsNullOrEmpty(environment))
            {
                labels[MetricNames.Labels.DeploymentEnvironment] = environment;
            }

            points.AddRange(s.Points.Where(p => p.Timestamp >= from && p.Timestamp <= to).Select(p => new MetricPoint(p.Timestamp, p.Value, labels)));
        }

        return points.OrderBy(p => p.Timestamp).ToList();
    }

    /// <summary>
    /// absent_over_time only returns samples where traffic is missing. Fill the step grid with 0 (traffic present) so
    /// the series reads like the fake's. When the whole window is absent the 1s are returned as they are: an unknown
    /// service and a silent one look the same.
    /// </summary>
    private static List<MetricPoint> FillPresent(List<MetricPoint> absent, string service, string? environment, DateTimeOffset from, DateTimeOffset to, TimeSpan step)
    {
        var grid = new List<DateTimeOffset>();
        for (var t = from; t <= to; t += step)
        {
            grid.Add(DateTimeOffset.FromUnixTimeMilliseconds(t.ToUnixTimeMilliseconds()));
        }

        if (absent.Count >= grid.Count)
        {
            return absent;
        }

        var labels = new Dictionary<string, string> { [MetricNames.Labels.ServiceName] = service };
        if (!string.IsNullOrEmpty(environment))
        {
            labels[MetricNames.Labels.DeploymentEnvironment] = environment;
        }

        var missing = absent.Select(p => p.Timestamp.ToUnixTimeSeconds()).ToHashSet();
        return grid.Select(t => new MetricPoint(t, missing.Contains(t.ToUnixTimeSeconds()) ? 1 : 0, labels)).ToList();
    }

    /// <summary>
    /// Deep-end T3: histogram_quantile cannot go above the highest finite bucket, so a p95 equal to it means
    /// "at least this". Label those points saturated=true.
    /// </summary>
    private async Task<List<MetricPoint>> MarkSaturatedAsync(List<MetricPoint> points, string service, string? environment, DateTimeOffset at, CancellationToken ct)
    {
        var buckets = await prometheus.QueryAsync(PromQlBuilder.BucketBoundaries(service, environment), at, ct);
        var top = buckets
            .Select(b => b.Labels.GetValueOrDefault("le"))
            .Select(le => double.TryParse(le, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : double.NaN)
            .Where(double.IsFinite)
            .DefaultIfEmpty(double.NaN)
            .Max();
        if (!double.IsFinite(top))
        {
            return points;
        }

        var topMs = top * 1000;
        return points.Select(p => p.Value >= topMs - SaturationEpsilonMs
            ? p with { Labels = new Dictionary<string, string>(p.Labels) { [MetricNames.Labels.Saturated] = "true" } }
            : p).ToList();
    }

    private static Dictionary<string, string> ParseAttributes(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Object)
        {
            return [];
        }

        return doc.RootElement.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString()! : p.Value.GetRawText());
    }
}
