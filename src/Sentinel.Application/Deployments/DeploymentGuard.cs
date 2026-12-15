using Sentinel.Contracts;
using Sentinel.Domain;

namespace Sentinel.Application.Deployments;

public enum GuardDecision
{
    Healthy,
    KeepWatching,
    ProposeRollback,
}

public static class DeploymentGuard
{
    public const string depGuardKind = "deployment.guard";
    public static readonly TimeSpan durPoll = TimeSpan.FromSeconds(30);

    public static GuardDecision Decide(VerificationResultKind depResult, DateTimeOffset tsNow, DateTimeOffset tsDeployedAt, TimeSpan durWatch) => depResult switch
    {
        VerificationResultKind.Passed => GuardDecision.Healthy,
        VerificationResultKind.Failed => GuardDecision.ProposeRollback,
        _ when tsNow < tsDeployedAt + durWatch => GuardDecision.KeepWatching,
        _ => GuardDecision.ProposeRollback,
    };
}
