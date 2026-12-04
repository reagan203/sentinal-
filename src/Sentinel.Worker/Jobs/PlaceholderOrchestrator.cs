using Sentinel.Contracts;
using Sentinel.Domain;

namespace Sentinel.Worker.Jobs;

/// <summary>
/// Used only when nothing else registered an IOrchestrator (Dev 2's state machine arrives in AI-02). Logs what it
/// was asked to do so the job path can be exercised end to end today.
/// </summary>
public sealed partial class PlaceholderOrchestrator(ILogger<PlaceholderOrchestrator> logger) : IOrchestrator
{
    public Task StartInvestigationAsync(Guid incidentId, CancellationToken ct)
    {
        LogCall(logger, nameof(StartInvestigationAsync), incidentId.ToString());
        return Task.CompletedTask;
    }

    public Task OnApprovalAsync(Guid remediationId, ApprovalDecision d, CancellationToken ct)
    {
        LogCall(logger, nameof(OnApprovalAsync), remediationId.ToString());
        return Task.CompletedTask;
    }

    public Task OnPipelineEventAsync(PipelineEvent e, CancellationToken ct)
    {
        LogCall(logger, nameof(OnPipelineEventAsync), e.ToString());
        return Task.CompletedTask;
    }

    public Task OnDeploymentAsync(Guid deploymentId, CancellationToken ct)
    {
        LogCall(logger, nameof(OnDeploymentAsync), deploymentId.ToString());
        return Task.CompletedTask;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Placeholder orchestrator: {Method}({Argument}) ignored until Dev 2's orchestrator is registered")]
    private static partial void LogCall(ILogger logger, string method, string argument);
}
