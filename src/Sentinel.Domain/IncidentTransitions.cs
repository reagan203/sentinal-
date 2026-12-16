namespace Sentinel.Domain;

/// <summary>
/// The 37 allowed transitions from SRS 6.1 (16 happy path) and 6.2 (21 branches), plus 12 from PL-24: Detected to
/// Closed (a false alarm or a duplicate report needs no investigation), Escalated from every state that waits for
/// GitHub (the run failed, or the pull request was closed or could not be opened), and back when a person re-runs the
/// deployment.
/// </summary>
public static class IncidentTransitions
{
    private static readonly HashSet<(IncidentState From, IncidentState To)> Allowed =
    [
        (IncidentState.Detected, IncidentState.Investigating),
        (IncidentState.Investigating, IncidentState.Diagnosing),
        (IncidentState.Diagnosing, IncidentState.AnalyzingCode),
        (IncidentState.AnalyzingCode, IncidentState.Remediating),
        (IncidentState.Remediating, IncidentState.Validating),
        (IncidentState.Validating, IncidentState.AwaitingApproval),
        (IncidentState.AwaitingApproval, IncidentState.Approved),
        (IncidentState.Approved, IncidentState.PullRequestOpened),
        (IncidentState.PullRequestOpened, IncidentState.CIRunning),
        (IncidentState.CIRunning, IncidentState.DeployingStaging),
        (IncidentState.DeployingStaging, IncidentState.VerifyingStaging),
        (IncidentState.VerifyingStaging, IncidentState.AwaitingProductionApproval),
        (IncidentState.AwaitingProductionApproval, IncidentState.DeployingProduction),
        (IncidentState.DeployingProduction, IncidentState.VerifyingRecovery),
        (IncidentState.VerifyingRecovery, IncidentState.Resolved),
        (IncidentState.Resolved, IncidentState.Closed),

        (IncidentState.Investigating, IncidentState.Escalated),
        (IncidentState.Diagnosing, IncidentState.NeedsHumanInvestigation),
        (IncidentState.NeedsHumanInvestigation, IncidentState.Closed),
        (IncidentState.AnalyzingCode, IncidentState.Escalated),
        (IncidentState.Remediating, IncidentState.Escalated),
        (IncidentState.Validating, IncidentState.ValidationFailed),
        (IncidentState.Validating, IncidentState.Escalated),
        (IncidentState.ValidationFailed, IncidentState.Remediating),
        (IncidentState.ValidationFailed, IncidentState.Escalated),
        (IncidentState.AwaitingApproval, IncidentState.Rejected),
        (IncidentState.Rejected, IncidentState.Remediating),
        (IncidentState.Rejected, IncidentState.Escalated),
        (IncidentState.CIRunning, IncidentState.CIFailed),
        (IncidentState.CIFailed, IncidentState.Remediating),
        (IncidentState.CIFailed, IncidentState.Escalated),
        (IncidentState.VerifyingStaging, IncidentState.StagingRegression),
        (IncidentState.StagingRegression, IncidentState.Escalated),
        (IncidentState.VerifyingRecovery, IncidentState.RollingBack),
        (IncidentState.RollingBack, IncidentState.RolledBack),
        (IncidentState.RolledBack, IncidentState.Escalated),
        (IncidentState.Escalated, IncidentState.Closed),

        (IncidentState.Detected, IncidentState.Closed),

        (IncidentState.Approved, IncidentState.Escalated),
        (IncidentState.PullRequestOpened, IncidentState.Escalated),
        (IncidentState.CIRunning, IncidentState.Escalated),
        (IncidentState.DeployingStaging, IncidentState.Escalated),
        (IncidentState.AwaitingProductionApproval, IncidentState.Escalated),
        (IncidentState.DeployingProduction, IncidentState.Escalated),
        (IncidentState.RollingBack, IncidentState.Escalated),
        (IncidentState.Escalated, IncidentState.DeployingStaging),
        (IncidentState.Escalated, IncidentState.AwaitingProductionApproval),
        (IncidentState.Escalated, IncidentState.DeployingProduction),
        (IncidentState.Escalated, IncidentState.RollingBack),
    ];

    /// <summary>Number of allowed transitions (49).</summary>
    public static int Count => Allowed.Count;

    /// <summary>True when <paramref name="from"/> may move to <paramref name="to"/>.</summary>
    /// <param name="from">Current state.</param>
    /// <param name="to">Requested state.</param>
    public static bool IsAllowed(IncidentState from, IncidentState to) => Allowed.Contains((from, to));

    /// <summary>Throws <see cref="InvalidTransitionException"/> unless the transition is allowed.</summary>
    /// <param name="from">Current state.</param>
    /// <param name="to">Requested state.</param>
    public static void EnsureAllowed(IncidentState from, IncidentState to)
    {
        if (!IsAllowed(from, to))
        {
            throw new InvalidTransitionException(from, to);
        }
    }
}
