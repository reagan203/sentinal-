using System.Text.Json;
using Sentinel.Domain.Entities;

namespace Sentinel.Contracts;

/// <summary>Persists the incident aggregate (PL-04, EF Core). Fake: InMemoryIncidentStore.</summary>
/// <remarks>
/// CT-08: save then load returns an equal aggregate; stored evidence cannot change after save.
/// CT-09: saving an incident whose <see cref="Incident.RowVersion"/> is stale throws
/// <see cref="Sentinel.Domain.ConcurrencyException"/>. On that exception, reload and re-decide.
/// </remarks>
public interface IIncidentStore
{
    /// <summary>Loads the full aggregate (evidence, findings, investigations with agent runs, remediations with validation runs and approvals), or null.</summary>
    /// <param name="id">Incident id.</param>
    /// <param name="ct">Cancellation token.</param>
    Task<Incident?> GetAsync(Guid id, CancellationToken ct);

    /// <summary>
    /// Inserts or updates the incident and inserts its new child rows in one transaction. Updates
    /// <see cref="Incident.RowVersion"/> on the passed instance on success. Existing evidence is never updated;
    /// findings whose evidence ids do not exist for the incident throw <see cref="Sentinel.Domain.UnknownEvidenceException"/>.
    /// </summary>
    /// <param name="incident">The aggregate as loaded (or new).</param>
    /// <param name="ct">Cancellation token.</param>
    /// <exception cref="Sentinel.Domain.ConcurrencyException">The incident changed since it was loaded.</exception>
    Task SaveAsync(Incident incident, CancellationToken ct);

    /// <summary>Appends evidence. Items whose id already exists are ignored (idempotent), never updated.</summary>
    /// <param name="incidentId">Incident id.</param>
    /// <param name="items">Items to append.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <exception cref="Sentinel.Domain.NotFoundException">The incident does not exist.</exception>
    Task AppendEvidenceAsync(Guid incidentId, IReadOnlyList<EvidenceItem> items, CancellationToken ct);
}

/// <summary>Persists then broadcasts incident events (PL-09). Fake: RecordingEventPublisher.</summary>
/// <remarks>
/// CT-10: sequences are strictly increasing and gap-free per incident, starting at 1, independent across
/// incidents. The event row is committed before any broadcast. Payloads over 16 KB throw <see cref="ArgumentException"/> (deep-end R2).
/// </remarks>
public interface IEventPublisher
{
    /// <summary>Stores the event with the next sequence for its incident, broadcasts it, and returns the sequence.</summary>
    /// <param name="e">Event; <see cref="IncidentEvent.Sequence"/> is ignored on input and set on return.</param>
    /// <param name="ct">Cancellation token.</param>
    Task<long> PublishAsync(IncidentEvent e, CancellationToken ct);
}

/// <summary>Time source. Use it instead of DateTime.UtcNow in anything testable.</summary>
public interface IClock
{
    /// <summary>Current UTC time.</summary>
    DateTimeOffset UtcNow { get; }
}

/// <summary>The SignalR envelope and timeline item (SRS 10.3).</summary>
/// <param name="IncidentId">Incident id.</param>
/// <param name="IncidentKey">Incident key, e.g. "INC-1042".</param>
/// <param name="Sequence">Per-incident gap-free sequence.</param>
/// <param name="Type">Event type, one of <see cref="IncidentEventTypes"/>.</param>
/// <param name="OccurredAt">When it occurred.</param>
/// <param name="Payload">Payload object (ids and short summaries only).</param>
public sealed record IncidentEventEnvelope(
    Guid IncidentId,
    string IncidentKey,
    long Sequence,
    string Type,
    DateTimeOffset OccurredAt,
    JsonElement Payload);

/// <summary>The 18 event names from SRS 10.2. Also the SignalR client method names.</summary>
public static class IncidentEventTypes
{
    /// <summary>New incident opened.</summary>
    public const string IncidentDetected = nameof(IncidentDetected);
    /// <summary>Any state transition.</summary>
    public const string IncidentStateChanged = nameof(IncidentStateChanged);
    /// <summary>Agent workflow begins.</summary>
    public const string InvestigationStarted = nameof(InvestigationStarted);
    /// <summary>Agent run begins.</summary>
    public const string AgentStarted = nameof(AgentStarted);
    /// <summary>Agent run ends.</summary>
    public const string AgentCompleted = nameof(AgentCompleted);
    /// <summary>Evidence item stored.</summary>
    public const string EvidenceCollected = nameof(EvidenceCollected);
    /// <summary>Hypothesis or conclusion stored.</summary>
    public const string FindingCreated = nameof(FindingCreated);
    /// <summary>Patch ready.</summary>
    public const string RemediationGenerated = nameof(RemediationGenerated);
    /// <summary>Sandbox finished.</summary>
    public const string ValidationCompleted = nameof(ValidationCompleted);
    /// <summary>Human action needed.</summary>
    public const string ApprovalRequired = nameof(ApprovalRequired);
    /// <summary>Approve or reject stored.</summary>
    public const string ApprovalRecorded = nameof(ApprovalRecorded);
    /// <summary>PR created.</summary>
    public const string PullRequestOpened = nameof(PullRequestOpened);
    /// <summary>CI/CD job status changed.</summary>
    public const string PipelineStageChanged = nameof(PipelineStageChanged);
    /// <summary>Pipeline reported a deploy.</summary>
    public const string DeploymentRecorded = nameof(DeploymentRecorded);
    /// <summary>Verifier verdict.</summary>
    public const string DeploymentVerified = nameof(DeploymentVerified);
    /// <summary>Rollback dispatched.</summary>
    public const string RollbackTriggered = nameof(RollbackTriggered);
    /// <summary>Handed to a human.</summary>
    public const string IncidentEscalated = nameof(IncidentEscalated);
    /// <summary>Recovery confirmed.</summary>
    public const string IncidentResolved = nameof(IncidentResolved);

    /// <summary>All 18 event types.</summary>
    public static IReadOnlyList<string> All { get; } =
    [
        IncidentDetected, IncidentStateChanged, InvestigationStarted, AgentStarted, AgentCompleted, EvidenceCollected,
        FindingCreated, RemediationGenerated, ValidationCompleted, ApprovalRequired, ApprovalRecorded,
        PullRequestOpened, PipelineStageChanged, DeploymentRecorded, DeploymentVerified, RollbackTriggered,
        IncidentEscalated, IncidentResolved,
    ];
}
