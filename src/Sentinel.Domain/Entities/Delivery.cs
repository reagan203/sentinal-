namespace Sentinel.Domain.Entities;

/// <summary>A deployment reported by the pipeline (table Deployments; FR-04).</summary>
public class Deployment
{
    /// <summary>Primary key.</summary>
    public Guid Id { get; set; }
    /// <summary>Deployed service.</summary>
    public Guid ServiceId { get; set; }
    /// <summary>Target environment.</summary>
    public Guid EnvironmentId { get; set; }
    /// <summary>Semantic version, e.g. "1.4.2".</summary>
    public string Version { get; set; } = string.Empty;
    /// <summary>Commit sha.</summary>
    public string CommitSha { get; set; } = string.Empty;
    /// <summary>Immutable image tag.</summary>
    public string ImageTag { get; set; } = string.Empty;
    /// <summary>Type.</summary>
    public DeploymentType Type { get; set; }
    /// <summary>Status.</summary>
    public DeploymentStatus Status { get; set; }
    /// <summary>Who or what triggered it (pipeline run id, user).</summary>
    public string TriggeredBy { get; set; } = string.Empty;
    /// <summary>Start time.</summary>
    public DateTimeOffset StartedAt { get; set; }
    /// <summary>Finish time.</summary>
    public DateTimeOffset? FinishedAt { get; set; }
}

/// <summary>A GitHub Actions run or job tracked for a remediation (table PipelineRuns).</summary>
public class PipelineRun
{
    /// <summary>Primary key.</summary>
    public Guid Id { get; set; }
    /// <summary>Remediation it belongs to, if any.</summary>
    public Guid? RemediationId { get; set; }
    /// <summary>GitHub run id.</summary>
    public long ExternalRunId { get; set; }
    /// <summary>X-GitHub-Delivery id; unique.</summary>
    public string DeliveryId { get; set; } = string.Empty;
    /// <summary>Workflow file or name.</summary>
    public string Workflow { get; set; } = string.Empty;
    /// <summary>Job name, if this row tracks a job.</summary>
    public string? Job { get; set; }
    /// <summary>Status.</summary>
    public PipelineRunStatus Status { get; set; }
    /// <summary>Conclusion once completed.</summary>
    public PipelineConclusion? Conclusion { get; set; }
    /// <summary>html_url of the run.</summary>
    public string Url { get; set; } = string.Empty;
    /// <summary>Start time.</summary>
    public DateTimeOffset? StartedAt { get; set; }
    /// <summary>Completion time.</summary>
    public DateTimeOffset? CompletedAt { get; set; }
}

/// <summary>A verifier verdict on a deployment (table DeploymentVerifications).</summary>
public class DeploymentVerification
{
    /// <summary>Primary key.</summary>
    public Guid Id { get; set; }
    /// <summary>Verified deployment.</summary>
    public Guid DeploymentId { get; set; }
    /// <summary>Baseline numbers as JSON (jsonb).</summary>
    public string Baseline { get; set; } = "{}";
    /// <summary>Post-deploy numbers as JSON (jsonb).</summary>
    public string Post { get; set; } = "{}";
    /// <summary>Verdict.</summary>
    public VerificationResultKind Result { get; set; }
    /// <summary>Human-readable reason.</summary>
    public string Reason { get; set; } = string.Empty;
    /// <summary>When it was checked.</summary>
    public DateTimeOffset CheckedAt { get; set; }
}
