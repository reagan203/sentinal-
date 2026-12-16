using Microsoft.Extensions.Options;
using Sentinel.Application.Orchestration;
using Sentinel.Contracts;
using Sentinel.Domain;
using Sentinel.Infrastructure.Jobs;
using Sentinel.Infrastructure.Remediations;

namespace Sentinel.Worker.Jobs;

/// <summary>
/// "approval.recorded" (PL-18): enqueued in the same transaction as the decision. For an approved rollback it first
/// dispatches the service's rollback workflow (idempotent on "rollback:{id}", deep-end O1), then hands the decision to the orchestrator.
/// A retry repeats nothing that already happened. When the last try to open the fix pull request fails too, the orchestrator
/// is told, so the incident does not stay Approved for good.
/// </summary>
public sealed class ApprovalRecordedHandler(ApprovalCommands approvals, IPipelineGateway gateway, IOrchestrator orchestrator,
    IOptions<OrchestrationOptions> orchestration, IOptions<JobOptions> jobs, IClock clock) : IJobHandler
{
    public string Kind => RemediationJobKinds.ApprovalRecorded;

    public async Task HandleAsync(JobContext context, CancellationToken ct)
    {
        var payload = context.Payload ?? throw new InvalidOperationException("approval.recorded job without a payload.");
        var remediationId = payload.GetProperty("remediationId").GetGuid();
        var decision = Enum.Parse<ApprovalDecision>(payload.GetProperty("decision").GetString()!);
        var kind = payload.TryGetProperty("kind", out var k) && k.GetString() is { } text ? Enum.Parse<RemediationKind>(text) : RemediationKind.CodePatch;

        if (kind == RemediationKind.Rollback)
        {
            if (decision == ApprovalDecision.Approved)
            {
                await approvals.DispatchRollbackAsync(remediationId, gateway, ct);

                // Only production is part of an incident's path; rolling staging back changes nothing for its users.
                if ((await approvals.GetRollbackAsync(remediationId, ct)).Environment == orchestration.Value.cfgProductionEnvironment)
                {
                    await orchestrator.OnApprovalAsync(remediationId, decision, ct);
                }
            }

            return;
        }

        try
        {
            await orchestrator.OnApprovalAsync(remediationId, decision, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException && decision == ApprovalDecision.Approved && context.Attempt >= jobs.Value.MaxAttempts)
        {
            await orchestrator.OnPipelineEventAsync(new PipelineEvent($"approval:{remediationId}:failed", 0, PipelineWorkflows.PullRequest, null,
                PipelineRunStatus.Completed, PipelineConclusion.Failure, string.Empty, null, remediationId, clock.UtcNow), ct);
            throw; // the job still ends Dead, with the error in the log
        }
    }
}
