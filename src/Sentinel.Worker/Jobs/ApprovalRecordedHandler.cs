using Sentinel.Contracts;
using Sentinel.Domain;
using Sentinel.Infrastructure.Jobs;
using Sentinel.Infrastructure.Remediations;

namespace Sentinel.Worker.Jobs;

/// <summary>
/// "approval.recorded" (PL-18): enqueued in the same transaction as the decision. For an approved rollback it first
/// dispatches rollback.yml (idempotent on "rollback:{id}", deep-end O1), then hands the decision to the orchestrator.
/// A retry repeats nothing that already happened.
/// </summary>
public sealed class ApprovalRecordedHandler(ApprovalCommands approvals, IPipelineGateway gateway, IOrchestrator orchestrator) : IJobHandler
{
    public string Kind => RemediationJobKinds.ApprovalRecorded;

    public async Task HandleAsync(JobContext context, CancellationToken ct)
    {
        var payload = context.Payload ?? throw new InvalidOperationException("approval.recorded job without a payload.");
        var remediationId = payload.GetProperty("remediationId").GetGuid();
        var decision = Enum.Parse<ApprovalDecision>(payload.GetProperty("decision").GetString()!);

        if (decision == ApprovalDecision.Approved)
        {
            await approvals.DispatchRollbackAsync(remediationId, gateway, ct); // no-op for a code patch
        }

        await orchestrator.OnApprovalAsync(remediationId, decision, ct);
    }
}
