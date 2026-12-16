namespace Sentinel.Domain.Entities;

/// <summary>The incident aggregate root (table Incidents).</summary>
public class Incident
{
    /// <summary>Primary key.</summary>
    public Guid Id { get; set; }
    /// <summary>Human key, e.g. "INC-1042". Unique.</summary>
    public string Key { get; set; } = string.Empty;
    /// <summary>Affected service.</summary>
    public Guid ServiceId { get; set; }
    /// <summary>Short title.</summary>
    public string Title { get; set; } = string.Empty;
    /// <summary>Severity.</summary>
    public Severity Severity { get; set; }
    /// <summary>Current lifecycle state.</summary>
    public IncidentState State { get; set; } = IncidentState.Detected;
    /// <summary>Dedup fingerprint (service + rule); 15-minute window.</summary>
    public string Fingerprint { get; set; } = string.Empty;
    /// <summary>When the incident opened.</summary>
    public DateTimeOffset StartedAt { get; set; }
    /// <summary>When recovery was confirmed.</summary>
    public DateTimeOffset? ResolvedAt { get; set; }
    /// <summary>Optimistic concurrency token (Postgres xmin). Set by the store; never edit by hand.</summary>
    public uint RowVersion { get; set; }
    /// <summary>Last event sequence issued for this incident (deep-end O3). Gap-free, starts at 0.</summary>
    public int LastSequence { get; set; }
    /// <summary>Workflow definition version the incident started on (deep-end O5).</summary>
    public int WorkflowVersion { get; set; } = 1;
    /// <summary>The delivery state whose GitHub run failed, so a re-run can carry on from it. Null: nothing failed.</summary>
    public IncidentState? FailedDeliveryState { get; set; }

    /// <summary>Append-only evidence.</summary>
    public List<EvidenceItem> Evidence { get; set; } = [];
    /// <summary>Findings (hypotheses, root cause, code location).</summary>
    public List<Finding> Findings { get; set; } = [];
    /// <summary>Investigations with their agent runs.</summary>
    public List<Investigation> Investigations { get; set; } = [];
    /// <summary>Remediations with validation runs and approvals.</summary>
    public List<Remediation> Remediations { get; set; } = [];

    /// <summary>Moves to <paramref name="to"/> if SRS section 6 allows it.</summary>
    /// <param name="to">Target state.</param>
    /// <exception cref="InvalidTransitionException">The transition is not allowed.</exception>
    public void TransitionTo(IncidentState to)
    {
        IncidentTransitions.EnsureAllowed(State, to);
        State = to;
    }
}

/// <summary>
/// A raw observation (table Evidence). Append-only: there are no setters, and a database trigger rejects UPDATE
/// and DELETE. Content is a JSON document.
/// </summary>
public sealed class EvidenceItem
{
    /// <summary>Creates an evidence item.</summary>
    /// <param name="id">Primary key.</param>
    /// <param name="incidentId">Owning incident.</param>
    /// <param name="type">Evidence type.</param>
    /// <param name="source">Where it came from, e.g. "prometheus", "postgres:TelemetryLogs", "github".</param>
    /// <param name="toolCallId">The agent tool call that produced it (FR-07: every item has one).</param>
    /// <param name="content">JSON document with the observation.</param>
    /// <param name="observedAt">When it was observed.</param>
    public EvidenceItem(Guid id, Guid incidentId, EvidenceType type, string source, string toolCallId, string content, DateTimeOffset observedAt)
    {
        Id = id;
        IncidentId = incidentId;
        Type = type;
        Source = source;
        ToolCallId = toolCallId;
        Content = content;
        ObservedAt = observedAt;
    }

    /// <summary>Primary key.</summary>
    public Guid Id { get; }
    /// <summary>Owning incident.</summary>
    public Guid IncidentId { get; }
    /// <summary>Evidence type.</summary>
    public EvidenceType Type { get; }
    /// <summary>Source system.</summary>
    public string Source { get; }
    /// <summary>Agent tool call id.</summary>
    public string ToolCallId { get; }
    /// <summary>JSON content (jsonb).</summary>
    public string Content { get; }
    /// <summary>Observation time.</summary>
    public DateTimeOffset ObservedAt { get; }
}

/// <summary>A persisted incident event (table IncidentEvents). Sequence is assigned by the publisher.</summary>
public class IncidentEvent
{
    /// <summary>bigserial primary key.</summary>
    public long Id { get; set; }
    /// <summary>Owning incident.</summary>
    public Guid IncidentId { get; set; }
    /// <summary>Per-incident, gap-free sequence starting at 1. Assigned by IEventPublisher; 0 before publishing.</summary>
    public int Sequence { get; set; }
    /// <summary>Event type, one of IncidentEventTypes.</summary>
    public string Type { get; set; } = string.Empty;
    /// <summary>JSON payload (jsonb). Ids and short summaries only (deep-end R2).</summary>
    public string Payload { get; set; } = "{}";
    /// <summary>When the event occurred.</summary>
    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>One investigation pass over an incident (table Investigations).</summary>
public class Investigation
{
    /// <summary>Primary key.</summary>
    public Guid Id { get; set; }
    /// <summary>Owning incident.</summary>
    public Guid IncidentId { get; set; }
    /// <summary>Status.</summary>
    public InvestigationStatus Status { get; set; }
    /// <summary>Start time.</summary>
    public DateTimeOffset StartedAt { get; set; }
    /// <summary>Completion time.</summary>
    public DateTimeOffset? CompletedAt { get; set; }
    /// <summary>Agent runs in this investigation.</summary>
    public List<AgentRun> AgentRuns { get; set; } = [];
}

/// <summary>An audited agent run (table AgentRuns; NFR-A1).</summary>
public class AgentRun
{
    /// <summary>Primary key.</summary>
    public Guid Id { get; set; }
    /// <summary>Owning investigation.</summary>
    public Guid InvestigationId { get; set; }
    /// <summary>Agent name.</summary>
    public string Agent { get; set; } = string.Empty;
    /// <summary>Status.</summary>
    public AgentRunStatus Status { get; set; }
    /// <summary>Model identifier.</summary>
    public string Model { get; set; } = string.Empty;
    /// <summary>Input as JSON (jsonb).</summary>
    public string Input { get; set; } = "{}";
    /// <summary>Output as JSON (jsonb).</summary>
    public string Output { get; set; } = "{}";
    /// <summary>Prompt input tokens.</summary>
    public int InputTokens { get; set; }
    /// <summary>Completion output tokens.</summary>
    public int OutputTokens { get; set; }
    /// <summary>Duration in milliseconds.</summary>
    public long DurationMs { get; set; }
    /// <summary>Start time.</summary>
    public DateTimeOffset StartedAt { get; set; }
}

/// <summary>A conclusion linked to evidence (table Findings).</summary>
public class Finding
{
    /// <summary>Primary key.</summary>
    public Guid Id { get; set; }
    /// <summary>Owning incident.</summary>
    public Guid IncidentId { get; set; }
    /// <summary>Agent run that produced it.</summary>
    public Guid? AgentRunId { get; set; }
    /// <summary>Kind.</summary>
    public FindingKind Kind { get; set; }
    /// <summary>Description.</summary>
    public string Description { get; set; } = string.Empty;
    /// <summary>Confidence 0.00 to 1.00 (numeric(3,2)).</summary>
    public decimal Confidence { get; set; }
    /// <summary>What observation would disprove it.</summary>
    public string? Disproof { get; set; }
    /// <summary>Supporting evidence ids; every id must exist for the incident.</summary>
    public List<Guid> EvidenceIds { get; set; } = [];
}

/// <summary>A proposed fix or rollback (table Remediations).</summary>
public class Remediation
{
    /// <summary>Primary key.</summary>
    public Guid Id { get; set; }
    /// <summary>Owning incident.</summary>
    public Guid IncidentId { get; set; }
    /// <summary>Kind.</summary>
    public RemediationKind Kind { get; set; }
    /// <summary>Fix branch, e.g. "sentinel/fix-INC-1042".</summary>
    public string? BranchName { get; set; }
    /// <summary>The commit the fix was written against: the sandbox tests it there and the pull request starts there.</summary>
    public string? BaseSha { get; set; }
    /// <summary>Unified diff.</summary>
    public string Diff { get; set; } = string.Empty;
    /// <summary>Explanation.</summary>
    public string Explanation { get; set; } = string.Empty;
    /// <summary>Risks.</summary>
    public string Risks { get; set; } = string.Empty;
    /// <summary>Attempt number, starting at 1.</summary>
    public int Attempt { get; set; } = 1;
    /// <summary>Status.</summary>
    public RemediationStatus Status { get; set; }
    /// <summary>Creation time.</summary>
    public DateTimeOffset CreatedAt { get; set; }
    /// <summary>Sandbox runs.</summary>
    public List<ValidationRun> ValidationRuns { get; set; } = [];
    /// <summary>Human decisions.</summary>
    public List<Approval> Approvals { get; set; } = [];
}

/// <summary>A sandbox validation run (table ValidationRuns).</summary>
public class ValidationRun
{
    /// <summary>Primary key.</summary>
    public Guid Id { get; set; }
    /// <summary>Owning remediation.</summary>
    public Guid RemediationId { get; set; }
    /// <summary>Outcome.</summary>
    public ValidationOutcome Outcome { get; set; }
    /// <summary>Passed test count.</summary>
    public int Passed { get; set; }
    /// <summary>Failed test count.</summary>
    public int Failed { get; set; }
    /// <summary>Parsed test report as JSON (jsonb).</summary>
    public string Report { get; set; } = "{}";
    /// <summary>Redacted build and test logs.</summary>
    public string Logs { get; set; } = string.Empty;
    /// <summary>Duration in milliseconds.</summary>
    public long DurationMs { get; set; }
    /// <summary>Execution time.</summary>
    public DateTimeOffset ExecutedAt { get; set; }
}

/// <summary>A human decision (table Approvals).</summary>
public class Approval
{
    /// <summary>Primary key.</summary>
    public Guid Id { get; set; }
    /// <summary>Remediation decided on.</summary>
    public Guid RemediationId { get; set; }
    /// <summary>Deciding user.</summary>
    public Guid UserId { get; set; }
    /// <summary>Decision.</summary>
    public ApprovalDecision Decision { get; set; }
    /// <summary>Reason; mandatory on rejection.</summary>
    public string? Reason { get; set; }
    /// <summary>Decision time.</summary>
    public DateTimeOffset CreatedAt { get; set; }
}
