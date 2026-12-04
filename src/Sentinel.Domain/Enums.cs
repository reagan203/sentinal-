namespace Sentinel.Domain;

/// <summary>Incident severity.</summary>
public enum Severity
{
    /// <summary>Minor degradation.</summary>
    Low,
    /// <summary>Noticeable degradation for some users.</summary>
    Medium,
    /// <summary>Significant user impact.</summary>
    High,
    /// <summary>Outage or severe user impact.</summary>
    Critical,
}

/// <summary>Kind of raw observation stored as evidence (SRS 9, Evidence.Type).</summary>
public enum EvidenceType
{
    /// <summary>A metric value or series.</summary>
    Metric,
    /// <summary>One or more log lines.</summary>
    Log,
    /// <summary>A trace or span.</summary>
    Trace,
    /// <summary>A deployment record.</summary>
    Deployment,
    /// <summary>A commit and its diff.</summary>
    Commit,
    /// <summary>A reference to a file, method and line range.</summary>
    CodeRef,
}

/// <summary>Kind of conclusion an agent draws (SRS 9, Findings.Kind).</summary>
public enum FindingKind
{
    /// <summary>A ranked candidate explanation with a disproof condition.</summary>
    Hypothesis,
    /// <summary>The accepted root cause.</summary>
    RootCause,
    /// <summary>The faulty file, method, line range and introducing commit.</summary>
    CodeLocation,
}

/// <summary>Kind of remediation (SRS 9, Remediations.Kind).</summary>
public enum RemediationKind
{
    /// <summary>A unified diff plus a regression test.</summary>
    CodePatch,
    /// <summary>A rollback to the last verified version.</summary>
    Rollback,
}

/// <summary>Lifecycle status of a remediation.</summary>
public enum RemediationStatus
{
    /// <summary>Generated, not yet validated.</summary>
    Proposed,
    /// <summary>Running in the sandbox.</summary>
    Validating,
    /// <summary>Sandbox outcome Passed; awaiting approval.</summary>
    Validated,
    /// <summary>Sandbox outcome Failed or Inconclusive.</summary>
    ValidationFailed,
    /// <summary>Approved by an Approver.</summary>
    Approved,
    /// <summary>Rejected by an Approver.</summary>
    Rejected,
    /// <summary>Pushed to a branch and a pull request opened.</summary>
    PullRequestOpened,
    /// <summary>Replaced by a newer attempt.</summary>
    Superseded,
}

/// <summary>Outcome of a sandbox validation run (SRS 9, ValidationRuns.Outcome).</summary>
public enum ValidationOutcome
{
    /// <summary>All tests passed.</summary>
    Passed,
    /// <summary>At least one test failed or the build failed.</summary>
    Failed,
    /// <summary>The run could not reach a verdict (timeout, infrastructure error).</summary>
    Inconclusive,
}

/// <summary>Human decision on a remediation or rollback.</summary>
public enum ApprovalDecision
{
    /// <summary>Approved.</summary>
    Approved,
    /// <summary>Rejected; a reason is mandatory.</summary>
    Rejected,
}

/// <summary>Why a deployment happened (SRS 9, Deployments.Type).</summary>
public enum DeploymentType
{
    /// <summary>An ordinary release.</summary>
    Normal,
    /// <summary>A Sentinel fix.</summary>
    Fix,
    /// <summary>A rollback to an earlier verified image.</summary>
    Rollback,
}

/// <summary>Status of a deployment.</summary>
public enum DeploymentStatus
{
    /// <summary>Deployment in progress.</summary>
    InProgress,
    /// <summary>Deployed successfully.</summary>
    Succeeded,
    /// <summary>The deployment itself failed.</summary>
    Failed,
}

/// <summary>GitHub Actions run or job status (maps queued/in_progress/completed).</summary>
public enum PipelineRunStatus
{
    /// <summary>queued, waiting, requested or pending.</summary>
    Queued,
    /// <summary>in_progress.</summary>
    InProgress,
    /// <summary>completed; see <see cref="PipelineConclusion"/>.</summary>
    Completed,
}

/// <summary>GitHub Actions conclusion of a completed run or job.</summary>
public enum PipelineConclusion
{
    /// <summary>success.</summary>
    Success,
    /// <summary>failure.</summary>
    Failure,
    /// <summary>cancelled.</summary>
    Cancelled,
    /// <summary>skipped.</summary>
    Skipped,
    /// <summary>timed_out.</summary>
    TimedOut,
    /// <summary>action_required (e.g. waiting for an environment reviewer).</summary>
    ActionRequired,
    /// <summary>neutral.</summary>
    Neutral,
    /// <summary>stale.</summary>
    Stale,
}

/// <summary>User role (FR-25).</summary>
public enum UserRole
{
    /// <summary>May approve or reject remediations and rollbacks, and call every write route.</summary>
    Approver,
    /// <summary>Read-only access.</summary>
    Viewer,
}

/// <summary>Verdict of the deployment verifier (SRS 11.4).</summary>
public enum VerificationResultKind
{
    /// <summary>The post-deploy window has not elapsed yet.</summary>
    Pending,
    /// <summary>Recovery or health confirmed.</summary>
    Passed,
    /// <summary>Regression detected.</summary>
    Failed,
    /// <summary>Not enough traffic or telemetry unavailable.</summary>
    Inconclusive,
}

/// <summary>Detection rule kind (SRS 9, DetectionRules.Kind; FR-05).</summary>
public enum DetectionRuleKind
{
    /// <summary>5xx ratio over the window.</summary>
    ErrorRate,
    /// <summary>p95 request latency in milliseconds.</summary>
    LatencyP95,
    /// <summary>Connection pool usage ratio.</summary>
    PoolUsage,
}

/// <summary>Status of an investigation.</summary>
public enum InvestigationStatus
{
    /// <summary>Running.</summary>
    Running,
    /// <summary>Completed.</summary>
    Completed,
    /// <summary>Failed.</summary>
    Failed,
}

/// <summary>Status of an agent run.</summary>
public enum AgentRunStatus
{
    /// <summary>Running.</summary>
    Running,
    /// <summary>Succeeded.</summary>
    Succeeded,
    /// <summary>Failed.</summary>
    Failed,
}
