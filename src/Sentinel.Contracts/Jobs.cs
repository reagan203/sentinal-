using System.Text.Json;

namespace Sentinel.Contracts;

/// <summary>
/// Durable job queue (addition beyond SRS A.1, agreed with Dev 2 at J-02; implemented by Dev 1 in PL-10).
/// The orchestrator uses it to re-queue itself after external triggers and to schedule durable timers
/// (deep-end O4): a timer is a job with a future <c>notBefore</c>, never Task.Delay.
/// </summary>
public interface IJobScheduler
{
    /// <summary>Enqueues a job. At most one active (Queued or Running) job exists per incident; a second enqueue for the same incident returns the existing job id.</summary>
    /// <param name="kind">Handler kind, e.g. "incident.run".</param>
    /// <param name="incidentId">Incident the job serialises on, or null.</param>
    /// <param name="payload">Optional JSON payload.</param>
    /// <param name="notBefore">Earliest run time; null means now (database clock).</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The job id.</returns>
    Task<Guid> EnqueueAsync(string kind, Guid? incidentId, JsonElement? payload, DateTimeOffset? notBefore, CancellationToken ct);
}

/// <summary>Well-known job kinds.</summary>
public static class JobKinds
{
    /// <summary>Runs the orchestrator for an incident.</summary>
    public const string IncidentRun = "incident.run";
    /// <summary>Prunes telemetry older than 6 hours (deep-end R3).</summary>
    public const string TelemetryPrune = "telemetry.prune";
    /// <summary>Worker liveness heartbeat.</summary>
    public const string SystemHeartbeat = "system.heartbeat";
}
