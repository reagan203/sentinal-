using System.Text.Json;

namespace Sentinel.Infrastructure.Jobs;

/// <summary>A job handler. One DI scope per job; resolved by <see cref="Kind"/>.</summary>
public interface IJobHandler
{
    /// <summary>Job kind this handler runs, e.g. "incident.run" (Sentinel.Contracts.JobKinds).</summary>
    string Kind { get; }

    /// <summary>
    /// Runs the job. <paramref name="ct"/> is cancelled when the lease is lost (another worker owns the job now; stop
    /// without side effects) or the worker is shutting down. Throwing fails the attempt and retries with backoff.
    /// </summary>
    Task HandleAsync(JobContext context, CancellationToken ct);
}

/// <summary>The claimed job as a handler sees it.</summary>
public sealed class JobContext
{
    private readonly List<PendingJob> _continuations = [];
    private JsonElement? _payload;

    public JobContext(Guid id, string kind, Guid? incidentId, string? payload, int attempt, long fencingToken, string? traceParent)
    {
        Id = id;
        Kind = kind;
        IncidentId = incidentId;
        PayloadJson = payload;
        Attempt = attempt;
        FencingToken = fencingToken;
        TraceParent = traceParent;
    }

    public Guid Id { get; }

    public string Kind { get; }

    public Guid? IncidentId { get; }

    /// <summary>Raw jsonb payload, or null.</summary>
    public string? PayloadJson { get; }

    /// <summary>1 on the first run.</summary>
    public int Attempt { get; }

    /// <summary>Incremented on every claim; stale tokens update nothing (deep-end O2).</summary>
    public long FencingToken { get; }

    public string? TraceParent { get; }

    /// <summary>The payload parsed once per job attempt; null when the job has none.</summary>
    public JsonElement? Payload => _payload ??= Parse(PayloadJson);

    /// <summary>Jobs inserted in the same transaction that marks this one Done; dropped if this attempt fails.</summary>
    public IReadOnlyList<PendingJob> Continuations => _continuations;

    /// <summary>
    /// Schedules a follow-up job that is inserted only if this job completes (durable timer, deep-end O4: pass a
    /// future <paramref name="notBefore"/> instead of Task.Delay). Returns the new job's id.
    /// </summary>
    public Guid Then(string kind, Guid? incidentId = null, string? payload = null, DateTimeOffset? notBefore = null)
    {
        var job = new PendingJob(Guid.NewGuid(), kind, incidentId, payload, notBefore, System.Diagnostics.Activity.Current?.Id ?? TraceParent);
        _continuations.Add(job);
        return job.Id;
    }

    private static JsonElement? Parse(string? json)
    {
        if (json is null)
        {
            return null;
        }

        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }
}

/// <summary>A job to insert later.</summary>
public sealed record PendingJob(Guid Id, string Kind, Guid? IncidentId, string? Payload, DateTimeOffset? NotBefore, string? TraceParent);

/// <summary>
/// The job running on the current async flow. Lets <see cref="PostgresJobScheduler"/> turn an enqueue for the
/// running job's own incident into a continuation: the one-active-job-per-incident index would otherwise make it a
/// no-op that returns the running job's id, and the follow-up (often a durable timer) would be lost.
/// </summary>
public static class AmbientJob
{
    private static readonly AsyncLocal<JobContext?> Slot = new();

    public static JobContext? Current => Slot.Value;

    /// <summary>Sets the ambient job for the rest of this async flow (the worker calls this around the handler).</summary>
    public static IDisposable Enter(JobContext job)
    {
        var previous = Slot.Value;
        Slot.Value = job;
        return new Restore(previous);
    }

    private sealed class Restore(JobContext? previous) : IDisposable
    {
        public void Dispose() => Slot.Value = previous;
    }
}
