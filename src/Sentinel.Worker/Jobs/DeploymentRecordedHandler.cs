using Microsoft.Extensions.Options;
using Sentinel.Application.Deployments;
using Sentinel.Application.Orchestration;
using Sentinel.Contracts;
using Sentinel.Infrastructure.Deployments;
using Sentinel.Infrastructure.Jobs;

namespace Sentinel.Worker.Jobs;

/// <summary>
/// "deployment.recorded" (PL-16): enqueued by POST /deployments in the same transaction as the Deployments row, so the
/// orchestrator hears about every recorded deployment even if the API restarts. Dev 2's verifier, recovery check and
/// guard start from IOrchestrator.OnDeploymentAsync.
/// </summary>
public sealed class DeploymentRecordedHandler(
    IOrchestrator orchestrator, IDeploymentCatalog depCatalog, IClock clock, IOptions<OrchestrationOptions> cfgOpts) : IJobHandler
{
    public string Kind => DeploymentJobKinds.Recorded;

    public async Task HandleAsync(JobContext context, CancellationToken ct)
    {
        var id = context.Payload is { } p && p.TryGetProperty("deploymentId", out var v) && v.TryGetGuid(out var g)
            ? g
            : throw new InvalidOperationException("deployment.recorded job without a deploymentId.");
        await orchestrator.OnDeploymentAsync(id, ct);

        var depFacts = await depCatalog.GetAsync(id, ct);
        if (depFacts is { IncidentId: null } && string.Equals(depFacts.Environment, cfgOpts.Value.cfgProductionEnvironment, StringComparison.OrdinalIgnoreCase))
            context.Then(DeploymentGuard.depGuardKind, payload: DeploymentGuardHandler.Payload(id), notBefore: clock.UtcNow + DeploymentGuard.durPoll);
    }
}
