namespace Sentinel.Contracts;

/// <summary>
/// The single place for metric and label names (telemetry guide section 7). Logical names are what callers pass to
/// <see cref="ITelemetryQuery.GetMetricSeriesAsync"/>; Prometheus names are what the Collector exports.
/// </summary>
public static class MetricNames
{
    /// <summary>Logical: 5xx ratio 0..1 over the window.</summary>
    public const string ErrorRate = "error_rate";
    /// <summary>Logical: requests per second.</summary>
    public const string RequestRate = "request_rate";
    /// <summary>Logical: request count over the window.</summary>
    public const string RequestCount = "request_count";
    /// <summary>Logical: p95 request latency in milliseconds.</summary>
    public const string P95LatencyMs = "p95_latency_ms";
    /// <summary>Logical: connections in use.</summary>
    public const string PoolInUse = "pool_in_use";
    /// <summary>Logical: maximum pool size.</summary>
    public const string PoolMax = "pool_max";
    /// <summary>Logical: pool usage percent 0..100.</summary>
    public const string PoolUsagePct = "pool_usage_pct";
    /// <summary>Logical: 1 when no request metric was seen in the last minute (deep-end T6).</summary>
    public const string TrafficAbsent = "traffic_absent";

    /// <summary>All logical metric names.</summary>
    public static IReadOnlyList<string> All { get; } =
        [ErrorRate, RequestRate, RequestCount, P95LatencyMs, PoolInUse, PoolMax, PoolUsagePct, TrafficAbsent];

    /// <summary>Prometheus metric names exported by the Collector.</summary>
    public static class Prometheus
    {
        /// <summary>Request counter (histogram _count).</summary>
        public const string RequestDurationCount = "http_server_request_duration_seconds_count";
        /// <summary>Request duration histogram buckets.</summary>
        public const string RequestDurationBucket = "http_server_request_duration_seconds_bucket";
        /// <summary>Connections in use (gauge).</summary>
        public const string PoolConnectionsInUse = "db_pool_connections_in_use";
        /// <summary>Maximum pool size (gauge).</summary>
        public const string PoolConnectionsMax = "db_pool_connections_max";
        /// <summary>In-flight requests (gauge).</summary>
        public const string ActiveRequests = "http_server_active_requests";
    }

    /// <summary>Prometheus label names. Bounded values only; never ids.</summary>
    public static class Labels
    {
        /// <summary>service.name (resource attribute promoted by resource_to_telemetry_conversion, deep-end T2).</summary>
        public const string ServiceName = "service_name";
        /// <summary>deployment.environment.</summary>
        public const string DeploymentEnvironment = "deployment_environment";
        /// <summary>service.version (deep-end T7).</summary>
        public const string ServiceVersion = "service_version";
        /// <summary>HTTP response status code.</summary>
        public const string StatusCode = "http_response_status_code";
        /// <summary>Route template.</summary>
        public const string Route = "http_route";
        /// <summary>Set to "true" when a p95 equals the highest finite bucket (deep-end T3).</summary>
        public const string Saturated = "saturated";
    }
}
