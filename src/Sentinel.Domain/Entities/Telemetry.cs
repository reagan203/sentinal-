namespace Sentinel.Domain.Entities;

/// <summary>A stored log record (table TelemetryLogs). Pruned to the last 6 hours.</summary>
public class TelemetryLog
{
    /// <summary>bigserial primary key.</summary>
    public long Id { get; set; }
    /// <summary>OpenTelemetry service.name, "unknown" when missing.</summary>
    public string ServiceName { get; set; } = "unknown";
    /// <summary>deployment.environment, "unknown" when missing.</summary>
    public string Environment { get; set; } = "unknown";
    /// <summary>Record time.</summary>
    public DateTimeOffset Timestamp { get; set; }
    /// <summary>Severity text, e.g. "Error".</summary>
    public string Severity { get; set; } = string.Empty;
    /// <summary>Redacted body text.</summary>
    public string Body { get; set; } = string.Empty;
    /// <summary>Hex trace id, if any.</summary>
    public string? TraceId { get; set; }
    /// <summary>Hex span id, if any.</summary>
    public string? SpanId { get; set; }
    /// <summary>Redacted attributes as a JSON object (jsonb).</summary>
    public string Attributes { get; set; } = "{}";
}

/// <summary>A stored span (table TelemetrySpans).</summary>
public class TelemetrySpan
{
    /// <summary>bigserial primary key.</summary>
    public long Id { get; set; }
    /// <summary>Hex trace id.</summary>
    public string TraceId { get; set; } = string.Empty;
    /// <summary>Hex span id.</summary>
    public string SpanId { get; set; } = string.Empty;
    /// <summary>Hex parent span id; null for the root span.</summary>
    public string? ParentSpanId { get; set; }
    /// <summary>OpenTelemetry service.name.</summary>
    public string ServiceName { get; set; } = "unknown";
    /// <summary>Span name.</summary>
    public string Name { get; set; } = string.Empty;
    /// <summary>Span start.</summary>
    public DateTimeOffset StartTime { get; set; }
    /// <summary>Duration in milliseconds.</summary>
    public double DurationMs { get; set; }
    /// <summary>Status: Unset, Ok or Error.</summary>
    public string Status { get; set; } = "Unset";
    /// <summary>Redacted attributes as a JSON object (jsonb).</summary>
    public string Attributes { get; set; } = "{}";
}
