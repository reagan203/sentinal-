using Sentinel.Domain;

namespace Sentinel.Infrastructure.Remediations;

/// <summary>Job kinds owned by the write side (PL-18).</summary>
public static class RemediationJobKinds
{
    /// <summary>
    /// A human decision was stored. The worker dispatches rollback.yml for an approved rollback, then calls
    /// IOrchestrator.OnApprovalAsync. Not serialised on the incident, so it never folds into a running incident.run.
    /// </summary>
    public const string ApprovalRecorded = "approval.recorded";
}

/// <summary>Problem type for a request that conflicts with the current state (409).</summary>
public static class ProblemTypes
{
    public const string InvalidState = "https://sentinel.dev/problems/invalid-state";
}

/// <summary>409 with the state the caller ran into (problem+json: type invalid-state, currentState).</summary>
public sealed class InvalidStateException(string message, string? currentState) : Exception(message)
{
    public string? CurrentState { get; } = currentState;
}

/// <summary>POST /incidents body (contracts/openapi.yaml CreateIncidentRequest).</summary>
public sealed record CreateIncidentRequest(Guid? ServiceId, string? Title, Severity? Severity, string? Fingerprint);

/// <summary>POST /incidents/{id}/close body (optional).</summary>
public sealed record CloseIncidentRequest(string? Reason);

/// <summary>POST /remediations/{id}/approve body.</summary>
public sealed record ApproveRequest(string? Comment);

/// <summary>POST /remediations/{id}/reject and /rollbacks/{id}/reject body.</summary>
public sealed record RejectRequest(string? Reason);

/// <summary>POST /services/{id}/rollback body.</summary>
public sealed record RollbackRequest(string? Environment, string? TargetVersion, string? Reason);

/// <summary>202 body: the job that will run.</summary>
public sealed record AcceptedDto(string Id, string Status);

/// <summary>contracts/openapi.yaml Approval.</summary>
public sealed record ApprovalDto(Guid Id, Guid RemediationId, Guid UserId, ApprovalDecision Decision, string? Reason, DateTimeOffset CreatedAt);

public enum RollbackStatus
{
    Proposed,
    Approved,
    Rejected,
    Dispatched,
    Completed,
    Failed,
}

/// <summary>contracts/openapi.yaml Rollback.</summary>
public sealed record RollbackDto(Guid Id, Guid ServiceId, Guid? IncidentId, string Environment, string TargetVersion, string TargetImageTag,
    RollbackStatus Status, string Reason, DateTimeOffset CreatedAt);

/// <summary>contracts/openapi.yaml PullRequest.</summary>
public sealed record PullRequestDto(int Number, string Url, string Branch, string HeadSha);

/// <summary>contracts/openapi.yaml PipelineRun.</summary>
public sealed record PipelineRunDto(Guid Id, long ExternalRunId, string Workflow, string? Job, PipelineRunStatus Status, PipelineConclusion? Conclusion,
    string Url, DateTimeOffset? StartedAt, DateTimeOffset? CompletedAt);

/// <summary>contracts/openapi.yaml RemediationPipeline.</summary>
public sealed record RemediationPipelineDto(Guid RemediationId, PullRequestDto? PullRequest, IReadOnlyList<PipelineRunDto> Runs);
