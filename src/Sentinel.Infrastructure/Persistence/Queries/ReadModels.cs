using System.Text.Json;
using Sentinel.Domain;
using Sentinel.Infrastructure.Remediations;

namespace Sentinel.Infrastructure.Persistence.Queries;

// Response models for the read API (PL-05). Shapes and names follow contracts/openapi.yaml; entities never leave
// the query layer.

public sealed record Paged<T>(IReadOnlyList<T> Items, int Page, int PageSize, long Total);

public sealed record ProjectDto(Guid Id, string Name, DateTimeOffset CreatedAt);

public sealed record ProjectDetailDto(Guid Id, string Name, DateTimeOffset CreatedAt, IReadOnlyList<ServiceDto> Services, IReadOnlyList<RepositoryDto> Repositories);

public sealed record EnvironmentDto(Guid Id, Guid ServiceId, string Name, string BaseUrl, bool RequiresApproval);

/// <param name="RepositoryId">The repository chosen for the service; null means the project's only one.</param>
/// <param name="Delivery">How fixes are written, tested and shipped, and what is still missing for that.</param>
public sealed record ServiceDto(Guid Id, Guid ProjectId, string Name, string Language, DateTimeOffset CreatedAt, Guid? RepositoryId, IReadOnlyList<EnvironmentDto> Environments,
    ServiceDeliveryDto Delivery);

/// <param name="Missing">Plain-word names of the settings without which Sentinel only diagnoses the service. Empty: it can be fixed.</param>
public sealed record ServiceDeliveryDto(string? CodePath, IReadOnlyList<string> PatchFolders, string? SandboxImage, string? DatabaseConnectionName,
    string? CiWorkflow, string? CdWorkflow, string? RollbackWorkflow, IReadOnlyList<string> Missing);

public sealed record RepositoryDto(Guid Id, Guid ProjectId, string Provider, string Owner, string Name, string DefaultBranch, long? InstallationId);

public sealed record DetectionRuleDto(Guid Id, Guid ServiceId, DetectionRuleKind Kind, double Threshold, int MinRequests, int Windows, bool Enabled);

public enum HealthStatus
{
    /// <summary>No telemetry in the last minute, or the telemetry store is unreachable: not known to be healthy.</summary>
    Unknown,
    Healthy,
    Degraded,
    Critical,
}

public sealed record ServiceHealthDto(Guid ServiceId, string Environment, double ErrorRate, double P95Ms, double PoolPct, double RequestRate,
    HealthStatus Status, bool Simulated, DateTimeOffset ObservedAt);

public sealed record MetricPointDto(DateTimeOffset Timestamp, double Value, IReadOnlyDictionary<string, string> Labels);

public sealed record MetricSeriesDto(Guid ServiceId, string Name, DateTimeOffset From, DateTimeOffset To, bool Simulated, IReadOnlyList<MetricPointDto> Points);

public sealed record EnvironmentStatusDto(Guid Id, Guid ServiceId, string ServiceName, string Name, string BaseUrl, bool RequiresApproval,
    string? CurrentVersion, string? CurrentCommitSha, DateTimeOffset? LastDeployedAt, HealthStatus Health);

public sealed record IncidentSummaryDto(Guid Id, string Key, Guid ServiceId, string ServiceName, string Title, Severity Severity,
    IncidentState State, DateTimeOffset StartedAt, DateTimeOffset? ResolvedAt);

/// <summary>How many incidents share a state and a severity.</summary>
public sealed record IncidentCountDto(IncidentState State, Severity Severity, long Count);

/// <summary>The Overview screen's incident figures: every count, and the newest incidents.</summary>
public sealed record IncidentOverviewDto(IReadOnlyList<IncidentCountDto> Counts, IReadOnlyList<IncidentSummaryDto> Recent);

public sealed record IncidentDetailDto(Guid Id, string Key, Guid ServiceId, string ServiceName, string Title, Severity Severity,
    IncidentState State, string Fingerprint, DateTimeOffset StartedAt, DateTimeOffset? ResolvedAt, int LastSequence, int WorkflowVersion,
    int EvidenceCount, int FindingCount);

public sealed record IncidentEventDto(Guid IncidentId, string IncidentKey, long Sequence, string Type, DateTimeOffset OccurredAt, JsonElement Payload);

public sealed record EvidenceDto(Guid Id, Guid IncidentId, EvidenceType Type, string Source, string ToolCallId, JsonElement Content, DateTimeOffset ObservedAt);

public sealed record FindingDto(Guid Id, Guid IncidentId, Guid? AgentRunId, FindingKind Kind, string Description, decimal Confidence,
    string? Disproof, IReadOnlyList<Guid> EvidenceIds);

public sealed record AgentRunDto(Guid Id, Guid InvestigationId, string Agent, AgentRunStatus Status, string Model, int InputTokens,
    int OutputTokens, long DurationMs, DateTimeOffset StartedAt);

public sealed record RemediationDto(Guid Id, Guid IncidentId, RemediationKind Kind, string? BranchName, string Explanation, string Risks,
    int Attempt, RemediationStatus Status, IReadOnlyList<string> FilesChanged, int LinesChanged, DateTimeOffset CreatedAt,
    RemediationRollbackDto? Rollback);

/// <summary>Where a Kind = Rollback remediation goes and how far it got; null for a code patch.</summary>
public sealed record RemediationRollbackDto(string Environment, string TargetVersion, string TargetImageTag, RollbackStatus Status);

public sealed record ValidationRunDto(Guid Id, Guid RemediationId, ValidationOutcome Outcome, int Passed, int Failed, JsonElement Report,
    string Logs, long DurationMs, DateTimeOffset ExecutedAt);

public static class JsonText
{
    /// <summary>Stored jsonb text as a JsonElement for responses.</summary>
    public static JsonElement Parse(string json)
    {
        using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(json) ? "{}" : json);
        return doc.RootElement.Clone();
    }
}
