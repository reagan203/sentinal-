namespace Sentinel.Contracts;

/// <summary>
/// Read-only access to telemetry. Metrics come from Prometheus, logs and traces from Postgres (real adapter, PL-08),
/// or from fixtures/inc-1042/telemetry (FixtureTelemetryQuery fake).
/// </summary>
/// <remarks>
/// Contract tests CT-01..CT-03: results are inside [from, to], ascending by time; an unknown service returns an
/// empty list and never throws. Callers should query windows ending about 10 s in the past (ingest freshness).
/// </remarks>
public interface ITelemetryQuery
{
    /// <summary>Returns a metric series for a service, ascending by timestamp, every point inside [from, to] (CT-01).</summary>
    /// <param name="service">OpenTelemetry service.name, e.g. "payments-api". Unknown services return an empty list.</param>
    /// <param name="metric">Logical metric name from <see cref="MetricNames"/> (e.g. <see cref="MetricNames.ErrorRate"/>).
    /// Unknown names throw <see cref="ArgumentException"/>.</param>
    /// <param name="from">Window start (inclusive).</param>
    /// <param name="to">Window end (inclusive).</param>
    /// <param name="ct">Cancellation token.</param>
    Task<IReadOnlyList<MetricPoint>> GetMetricSeriesAsync(string service, string metric, DateTimeOffset from, DateTimeOffset to, CancellationToken ct);

    /// <summary>
    /// Searches logs for a service in [from, to], returned in ascending time order (CT-02). When more than
    /// <paramref name="limit"/> match, the newest ones are kept. <paramref name="limit"/> is capped at 200.
    /// </summary>
    /// <param name="service">Service name. Unknown services return an empty list.</param>
    /// <param name="text">Optional case-insensitive text filter on the body; null or empty matches everything.</param>
    /// <param name="from">Window start (inclusive).</param>
    /// <param name="to">Window end (inclusive).</param>
    /// <param name="limit">Maximum records, capped at 200.</param>
    /// <param name="ct">Cancellation token.</param>
    Task<IReadOnlyList<LogRecord>> SearchLogsAsync(string service, string? text, DateTimeOffset from, DateTimeOffset to, int limit, CancellationToken ct);

    /// <summary>Returns the slowest traces whose root span started in [from, to], slowest first.</summary>
    /// <param name="service">Service name. Unknown services return an empty list.</param>
    /// <param name="from">Window start (inclusive).</param>
    /// <param name="to">Window end (inclusive).</param>
    /// <param name="limit">Maximum traces.</param>
    /// <param name="ct">Cancellation token.</param>
    Task<IReadOnlyList<TraceSummary>> GetSlowTracesAsync(string service, DateTimeOffset from, DateTimeOffset to, int limit, CancellationToken ct);
}

/// <summary>
/// Optional extra of an <see cref="ITelemetryQuery"/> adapter that can tell deployment environments apart. Callers use
/// the <see cref="TelemetryQueryExtensions"/> overload, which falls back when an adapter holds a single environment.
/// </summary>
public interface IEnvironmentTelemetryQuery
{
    /// <summary>The metric series of one deployment.environment; null or empty means all environments.</summary>
    /// <param name="service">service.name.</param>
    /// <param name="metric">Logical metric name from <see cref="MetricNames"/>.</param>
    /// <param name="from">Window start (inclusive).</param>
    /// <param name="to">Window end (inclusive).</param>
    /// <param name="environment">"staging" or "production".</param>
    /// <param name="ct">Cancellation token.</param>
    Task<IReadOnlyList<MetricPoint>> GetMetricSeriesAsync(string service, string metric, DateTimeOffset from, DateTimeOffset to, string? environment, CancellationToken ct);
}

/// <summary>Environment-aware metric reads for any adapter.</summary>
public static class TelemetryQueryExtensions
{
    /// <summary>
    /// The series for one deployment environment: a staging deployment is judged on staging's metrics, not on the
    /// host's default environment. An adapter without <see cref="IEnvironmentTelemetryQuery"/> returns its only series.
    /// </summary>
    /// <param name="telemetry">The adapter.</param>
    /// <param name="service">service.name.</param>
    /// <param name="metric">Logical metric name from <see cref="MetricNames"/>.</param>
    /// <param name="from">Window start (inclusive).</param>
    /// <param name="to">Window end (inclusive).</param>
    /// <param name="environment">"staging" or "production".</param>
    /// <param name="ct">Cancellation token.</param>
    public static Task<IReadOnlyList<MetricPoint>> GetMetricSeriesAsync(
        this ITelemetryQuery telemetry, string service, string metric, DateTimeOffset from, DateTimeOffset to, string? environment, CancellationToken ct) =>
        telemetry is IEnvironmentTelemetryQuery perEnvironment
            ? perEnvironment.GetMetricSeriesAsync(service, metric, from, to, environment, ct)
            : telemetry.GetMetricSeriesAsync(service, metric, from, to, ct);
}

/// <summary>One metric sample.</summary>
/// <param name="Timestamp">Sample time.</param>
/// <param name="Value">Value (ratio, milliseconds, count or percent depending on the metric). Never NaN or infinity.</param>
/// <param name="Labels">Labels. The real adapter adds "saturated"="true" when a p95 equals the top bucket (deep-end T3: the value means "at least").</param>
public sealed record MetricPoint(DateTimeOffset Timestamp, double Value, IReadOnlyDictionary<string, string> Labels);

/// <summary>A stored, redacted log record.</summary>
/// <param name="Timestamp">Record time.</param>
/// <param name="ServiceName">service.name.</param>
/// <param name="Environment">deployment.environment.</param>
/// <param name="Severity">Severity text, e.g. "Error".</param>
/// <param name="Body">Redacted body.</param>
/// <param name="TraceId">Hex trace id, if any.</param>
/// <param name="SpanId">Hex span id, if any.</param>
/// <param name="Attributes">Redacted attributes.</param>
public sealed record LogRecord(
    DateTimeOffset Timestamp,
    string ServiceName,
    string Environment,
    string Severity,
    string Body,
    string? TraceId,
    string? SpanId,
    IReadOnlyDictionary<string, string> Attributes);

/// <summary>Summary of one trace: its root span and the slowest span inside it.</summary>
/// <param name="TraceId">Hex trace id.</param>
/// <param name="RootName">Root span name.</param>
/// <param name="DurationMs">Root span duration in milliseconds.</param>
/// <param name="Status">Root span status: Unset, Ok or Error.</param>
/// <param name="SlowestSpanName">Name of the slowest non-root span (the root's name when there are no children).</param>
/// <param name="SlowestSpanMs">Duration of that span in milliseconds.</param>
/// <param name="StartTime">Root span start.</param>
public sealed record TraceSummary(
    string TraceId,
    string RootName,
    double DurationMs,
    string Status,
    string SlowestSpanName,
    double SlowestSpanMs,
    DateTimeOffset StartTime);

/// <summary>Thrown by the real telemetry adapter when Prometheus or Postgres cannot be reached, so the verifier can answer Inconclusive.</summary>
public sealed class TelemetryUnavailableException : Exception
{
    /// <summary>Creates the exception.</summary>
    /// <param name="message">What was unavailable.</param>
    /// <param name="inner">Underlying exception.</param>
    public TelemetryUnavailableException(string message, Exception? inner = null) : base(message, inner) { }
}
