using System.Diagnostics;
using System.Text.Json;
using Sentinel.Contracts;

namespace Sentinel.Infrastructure.Jobs;

/// <summary>
/// IJobScheduler on the Jobs table (PL-10). Stores the caller's W3C traceparent so the worker continues the trace
/// (deep-end T9). An enqueue for the incident whose job is running on this async flow becomes a continuation of that
/// job, inserted when it completes (see <see cref="AmbientJob"/>).
/// </summary>
public sealed class PostgresJobScheduler(JobQueue queue) : IJobScheduler
{
    public Task<Guid> EnqueueAsync(string kind, Guid? incidentId, JsonElement? payload, DateTimeOffset? notBefore, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(kind);
        var json = payload is { ValueKind: not JsonValueKind.Undefined and not JsonValueKind.Null } p ? p.GetRawText() : null;

        if (AmbientJob.Current is { } running && incidentId is not null && running.IncidentId == incidentId)
        {
            return Task.FromResult(running.Then(kind, incidentId, json, notBefore));
        }

        var traceParent = Activity.Current is { IdFormat: ActivityIdFormat.W3C } activity ? activity.Id : null;
        return queue.EnqueueAsync(new PendingJob(Guid.NewGuid(), kind, incidentId, json, notBefore, traceParent), ct);
    }
}
