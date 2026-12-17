namespace Sentinel.Infrastructure.Persistence.Entities;

/// <summary>Job queue row (addition beyond SRS 9; PL-10, deep-end O2/O4/T9).</summary>
public class Job
{
    public Guid Id { get; set; }
    public string Kind { get; set; } = string.Empty;
    public Guid? IncidentId { get; set; }
    public string? Payload { get; set; }
    public DateTimeOffset NotBefore { get; set; }
    public DateTimeOffset? LeasedUntil { get; set; }
    public string? LeaseOwner { get; set; }
    public long FencingToken { get; set; }
    public int Attempts { get; set; }
    public JobStatus Status { get; set; } = JobStatus.Queued;
    public string? TraceParent { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public string? LastError { get; set; }
}

public enum JobStatus
{
    Queued,
    Running,
    Done,
    Failed,
    Dead,
}

/// <summary>Raw GitHub webhook delivery (addition beyond SRS 9; PL-15, deep-end O6).</summary>
public class WebhookDelivery
{
    public string DeliveryId { get; set; } = string.Empty;
    public string Event { get; set; } = string.Empty;
    public DateTimeOffset ReceivedAt { get; set; }
    public DateTimeOffset? ProcessedAt { get; set; }
    public WebhookDeliveryStatus Status { get; set; } = WebhookDeliveryStatus.Received;
    public string RawBody { get; set; } = "{}";
    public string? Error { get; set; }
}

public enum WebhookDeliveryStatus
{
    Received,
    Processed,
    Failed,
    Ignored,
}

/// <summary>Result of an idempotent external side effect (addition beyond SRS 9; PL-14, deep-end O1).</summary>
public class IdempotencyKey
{
    public string Key { get; set; } = string.Empty;
    public string Operation { get; set; } = string.Empty;
    public string Result { get; set; } = "{}";
    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>A value saved on the Settings page, on top of the environment (addition beyond SRS 9; PL-25). Never a secret.</summary>
public class SavedSetting
{
    public string Key { get; set; } = string.Empty;
    public string Value { get; set; } = string.Empty;
    public DateTimeOffset UpdatedAt { get; set; }
    public Guid? UpdatedBy { get; set; }
}

/// <summary>What the API or the worker last said it runs with (addition beyond SRS 9; PL-25). One row per kind of process.</summary>
public class HostReport
{
    public string Host { get; set; } = string.Empty;
    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset ReportedAt { get; set; }
    public string Report { get; set; } = "{}";
}
