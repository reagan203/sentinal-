using Sentinel.Domain;

namespace Sentinel.Contracts;

/// <summary>Opens pull requests and drives GitHub Actions (PL-14). Fake: SimulatedPipelineGateway.</summary>
/// <remarks>
/// CT-07: returns PR number and url; every run status maps to <see cref="PipelineRunStatus"/>. Side effects are
/// idempotent (deep-end O1): opening a PR for a branch that already has one returns the existing PR.
/// </remarks>
public interface IPipelineGateway
{
    /// <summary>Pushes the patch to the branch and opens (or returns the existing) pull request.</summary>
    /// <param name="request">PR request.</param>
    /// <param name="ct">Cancellation token.</param>
    Task<PullRequestInfo> OpenPullRequestAsync(OpenPrRequest request, CancellationToken ct);

    /// <summary>Dispatches a workflow (workflow_dispatch). Inputs should include an idempotency key.</summary>
    /// <param name="workflow">Workflow file name, e.g. "rollback.yml".</param>
    /// <param name="inputs">Workflow inputs.</param>
    /// <param name="ct">Cancellation token.</param>
    Task DispatchWorkflowAsync(string workflow, IReadOnlyDictionary<string, string> inputs, CancellationToken ct);

    /// <summary>Returns the current state of a workflow run.</summary>
    /// <param name="runId">GitHub run id.</param>
    /// <param name="ct">Cancellation token.</param>
    Task<PipelineRunInfo> GetRunAsync(long runId, CancellationToken ct);
}

/// <summary>A request to open a fix PR (FR-14).</summary>
/// <param name="RepositoryId">Repositories.Id as a string.</param>
/// <param name="IncidentKey">Incident key, e.g. "INC-1042".</param>
/// <param name="BranchName">Fix branch, e.g. "sentinel/fix-INC-1042".</param>
/// <param name="Title">PR title.</param>
/// <param name="Body">PR body (SRS A.3 template).</param>
/// <param name="Labels">Labels; must include "sentinel" and "incident:{key}".</param>
/// <param name="UnifiedDiff">The approved patch.</param>
/// <param name="BaseSha">Commit the patch applies to.</param>
public sealed record OpenPrRequest(
    string RepositoryId,
    string IncidentKey,
    string BranchName,
    string Title,
    string Body,
    IReadOnlyList<string> Labels,
    string UnifiedDiff,
    string BaseSha);

/// <summary>An opened pull request.</summary>
/// <param name="Number">PR number.</param>
/// <param name="Url">html_url.</param>
/// <param name="Branch">Head branch.</param>
/// <param name="HeadSha">Head commit sha.</param>
public sealed record PullRequestInfo(int Number, string Url, string Branch, string HeadSha);

/// <summary>State of a workflow run.</summary>
/// <param name="RunId">GitHub run id.</param>
/// <param name="Workflow">Workflow name.</param>
/// <param name="Status">Status.</param>
/// <param name="Conclusion">Conclusion when completed.</param>
/// <param name="Url">html_url.</param>
/// <param name="Jobs">Jobs in the run.</param>
public sealed record PipelineRunInfo(
    long RunId,
    string Workflow,
    PipelineRunStatus Status,
    PipelineConclusion? Conclusion,
    string Url,
    IReadOnlyList<PipelineJobInfo> Jobs);

/// <summary>State of one job in a run.</summary>
/// <param name="Name">Job name.</param>
/// <param name="Status">Status.</param>
/// <param name="Conclusion">Conclusion when completed.</param>
/// <param name="Url">html_url of the job, if known.</param>
public sealed record PipelineJobInfo(string Name, PipelineRunStatus Status, PipelineConclusion? Conclusion, string? Url);

/// <summary>A pipeline change delivered by webhook or polling, passed to IOrchestrator.OnPipelineEventAsync.</summary>
/// <param name="DeliveryId">X-GitHub-Delivery id, or "poll:{runId}:{status}" for the polling fallback.</param>
/// <param name="RunId">GitHub run id.</param>
/// <param name="Workflow">Workflow name.</param>
/// <param name="Job">Job name for workflow_job events; null for workflow_run.</param>
/// <param name="Status">Status.</param>
/// <param name="Conclusion">Conclusion when completed.</param>
/// <param name="Url">html_url.</param>
/// <param name="HeadBranch">Head branch, used to link the run to a remediation.</param>
/// <param name="RemediationId">Linked remediation, when known.</param>
/// <param name="OccurredAt">When GitHub reported it.</param>
public sealed record PipelineEvent(
    string DeliveryId,
    long RunId,
    string Workflow,
    string? Job,
    PipelineRunStatus Status,
    PipelineConclusion? Conclusion,
    string Url,
    string? HeadBranch,
    Guid? RemediationId,
    DateTimeOffset OccurredAt);
