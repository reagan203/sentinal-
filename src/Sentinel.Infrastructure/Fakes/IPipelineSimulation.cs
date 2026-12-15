using Sentinel.Contracts;

namespace Sentinel.Infrastructure.Fakes;

/// <summary>
/// What <see cref="SimulatedPipelineGateway"/> hands over once it has opened a PR or accepted a dispatch, so fake mode
/// produces the same pipeline facts GitHub would: workflow runs, the merge and the deployments cd.yml and
/// rollback.yml report. The worker implements it with durable jobs; without one (tests, the API) nothing follows.
/// </summary>
public interface IPipelineSimulation
{
    /// <summary>A fix PR was opened (first call for this branch only).</summary>
    Task PullRequestOpenedAsync(PullRequestInfo pr, string incidentKey, long ciRunId, CancellationToken ct);

    /// <summary>A workflow was dispatched (first call for this idempotency key only).</summary>
    Task WorkflowDispatchedAsync(string workflow, IReadOnlyDictionary<string, string> inputs, long runId, CancellationToken ct);
}
