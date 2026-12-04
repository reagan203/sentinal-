using Sentinel.Contracts;
using Sentinel.Infrastructure.Jobs;

namespace Sentinel.Worker.Jobs;

/// <summary>"incident.run": hands the incident to the orchestrator (Dev 2's state machine; a logging placeholder until AI-02).</summary>
public sealed class IncidentRunHandler(IOrchestrator orchestrator) : IJobHandler
{
    public string Kind => JobKinds.IncidentRun;

    public Task HandleAsync(JobContext context, CancellationToken ct)
    {
        var incidentId = context.IncidentId
            ?? throw new InvalidOperationException($"Job {context.Id} ({Kind}) has no incident id.");
        return orchestrator.StartInvestigationAsync(incidentId, ct);
    }
}
