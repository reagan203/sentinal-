namespace Sentinel.Domain;

/// <summary>
/// The 25 incident lifecycle states from SRS section 6. Happy path first, then branches and failure paths.
/// Only the transitions in <see cref="IncidentTransitions"/> (SRS 6.1 and 6.2) are legal; anything else throws <see cref="InvalidTransitionException"/>.
/// </summary>
public enum IncidentState
{
    /// <summary>A detection rule held for two consecutive windows.</summary>
    Detected,
    /// <summary>The orchestrator started the Investigation agent.</summary>
    Investigating,
    /// <summary>At least three evidence items were collected; hypotheses are being ranked.</summary>
    Diagnosing,
    /// <summary>Diagnosis is confident and code-related; locating file, method and commit.</summary>
    AnalyzingCode,
    /// <summary>Suspect file and method located; producing a patch.</summary>
    Remediating,
    /// <summary>Patch produced and passed the guards; running in the sandbox.</summary>
    Validating,
    /// <summary>Sandbox reported Passed; waiting for a human approver.</summary>
    AwaitingApproval,
    /// <summary>An approver approved the remediation.</summary>
    Approved,
    /// <summary>The fix branch and pull request were created.</summary>
    PullRequestOpened,
    /// <summary>The ci.yml run started (webhook).</summary>
    CIRunning,
    /// <summary>The PR merged and cd.yml is deploying staging.</summary>
    DeployingStaging,
    /// <summary>The staging deployment was recorded; the verifier is checking it.</summary>
    VerifyingStaging,
    /// <summary>Staging verified Passed; waiting for the GitHub Environment reviewer.</summary>
    AwaitingProductionApproval,
    /// <summary>The GitHub production environment was approved; deploying.</summary>
    DeployingProduction,
    /// <summary>The production deployment was recorded; waiting for three healthy minutes.</summary>
    VerifyingRecovery,
    /// <summary>Three consecutive healthy production minutes observed.</summary>
    Resolved,
    /// <summary>A human closed the incident and the report was generated. Terminal.</summary>
    Closed,
    /// <summary>Top hypothesis confidence below 0.6.</summary>
    NeedsHumanInvestigation,
    /// <summary>A mandatory step failed or retries were exhausted; handed to a human.</summary>
    Escalated,
    /// <summary>The sandbox reported Failed.</summary>
    ValidationFailed,
    /// <summary>The approver rejected the remediation with a reason.</summary>
    Rejected,
    /// <summary>ci.yml concluded with a failure.</summary>
    CIFailed,
    /// <summary>The verifier reported staging Failed.</summary>
    StagingRegression,
    /// <summary>Rollback approved and dispatched.</summary>
    RollingBack,
    /// <summary>The rollback deployment was verified.</summary>
    RolledBack,
}
