using Sentinel.Domain;
using Sentinel.Domain.Entities;

namespace Sentinel.Contracts;

// Dev 2 owns the contracts in this file (AI-01, AI-02, AI-12). Signatures are exactly SRS A.1; record members that
// A.1 does not spell out are kept minimal and are Dev 2's to extend in the J-02 PR.

/// <summary>LLM access behind one interface (Claude, GPT, or replay). Owner: Dev 2.</summary>
public interface ILlmProvider
{
    /// <summary>Completes a request.</summary>
    /// <param name="request">Request.</param>
    /// <param name="ct">Cancellation token.</param>
    Task<LlmResponse> CompleteAsync(LlmRequest request, CancellationToken ct);
}

/// <summary>An LLM request. Owner: Dev 2 (members to be defined in AI-01).</summary>
/// <param name="Agent">Calling agent name.</param>
/// <param name="Prompt">Prompt text.</param>
public sealed record LlmRequest(string Agent, string Prompt);

/// <summary>An LLM response. Owner: Dev 2 (members to be defined in AI-01).</summary>
/// <param name="Model">Model identifier.</param>
/// <param name="Content">Response text.</param>
/// <param name="InputTokens">Prompt tokens.</param>
/// <param name="OutputTokens">Completion tokens.</param>
public sealed record LlmResponse(string Model, string Content, int InputTokens, int OutputTokens);

/// <summary>Deterministic incident workflow. Owner: Dev 2. Hosted by Dev 1's worker and called by the API and webhooks.</summary>
public interface IOrchestrator
{
    /// <summary>Starts (or resumes) the investigation. Idempotent per incident id (CT-12).</summary>
    /// <param name="incidentId">Incident id.</param>
    /// <param name="ct">Cancellation token.</param>
    Task StartInvestigationAsync(Guid incidentId, CancellationToken ct);

    /// <summary>Applies a human approval decision.</summary>
    /// <param name="remediationId">Remediation id.</param>
    /// <param name="d">Decision.</param>
    /// <param name="ct">Cancellation token.</param>
    Task OnApprovalAsync(Guid remediationId, ApprovalDecision d, CancellationToken ct);

    /// <summary>Applies a pipeline event (webhook or polling).</summary>
    /// <param name="e">Event.</param>
    /// <param name="ct">Cancellation token.</param>
    Task OnPipelineEventAsync(PipelineEvent e, CancellationToken ct);

    /// <summary>Applies a recorded deployment.</summary>
    /// <param name="deploymentId">Deployment id.</param>
    /// <param name="ct">Cancellation token.</param>
    Task OnDeploymentAsync(Guid deploymentId, CancellationToken ct);
}

/// <summary>One reasoning step. Owner: Dev 2.</summary>
public interface IIncidentAgent
{
    /// <summary>Agent name.</summary>
    string Name { get; }

    /// <summary>Runs the agent.</summary>
    /// <param name="ctx">Context.</param>
    /// <param name="ct">Cancellation token.</param>
    Task<AgentResult> ExecuteAsync(AgentContext ctx, CancellationToken ct);
}

/// <summary>Agent input (SRS A.1).</summary>
/// <param name="IncidentId">Incident id.</param>
/// <param name="ServiceName">Service name.</param>
/// <param name="RepositoryId">Repository id.</param>
/// <param name="Evidence">Evidence so far.</param>
/// <param name="PreviousFindings">Findings so far.</param>
/// <param name="Attempt">Attempt number.</param>
/// <param name="Project">The service's code; an agent may only name or change files below its allowed roots.</param>
public sealed record AgentContext(
    Guid IncidentId,
    string ServiceName,
    string RepositoryId,
    IReadOnlyList<EvidenceItem> Evidence,
    IReadOnlyList<AgentFinding> PreviousFindings,
    int Attempt,
    CodeProject? Project = null);

/// <summary>Agent output (SRS A.1).</summary>
/// <param name="AgentName">Agent name.</param>
/// <param name="Succeeded">Whether the agent succeeded.</param>
/// <param name="Summary">Short summary.</param>
/// <param name="NewEvidence">Evidence gathered.</param>
/// <param name="Findings">Findings produced.</param>
/// <param name="NextActions">Suggested next actions (advisory; control flow stays in C#).</param>
public sealed record AgentResult(
    string AgentName,
    bool Succeeded,
    string Summary,
    IReadOnlyList<EvidenceItem> NewEvidence,
    IReadOnlyList<AgentFinding> Findings,
    IReadOnlyList<string> NextActions);

/// <summary>A finding as exchanged between agents. Owner: Dev 2; mirrors the Findings table.</summary>
/// <param name="Kind">Kind.</param>
/// <param name="Description">Description.</param>
/// <param name="Confidence">Confidence 0..1.</param>
/// <param name="EvidenceIds">Supporting evidence ids.</param>
/// <param name="Disproof">What would disprove it.</param>
public sealed record AgentFinding(FindingKind Kind, string Description, decimal Confidence, IReadOnlyList<Guid> EvidenceIds, string? Disproof);

/// <summary>Verifies a deployment (SRS 11.4). Owner: Dev 2. Called by Dev 1's gate endpoint.</summary>
/// <remarks>CT-13: returns Pending until the post-deploy window has elapsed.</remarks>
public interface IDeploymentVerifier
{
    /// <summary>Verifies a deployment.</summary>
    /// <param name="deploymentId">Deployment id.</param>
    /// <param name="ct">Cancellation token.</param>
    Task<VerificationResult> VerifyAsync(Guid deploymentId, CancellationToken ct);
}

/// <summary>A verification verdict (SRS 10.4).</summary>
/// <param name="Result">Verdict.</param>
/// <param name="Baseline">Baseline numbers (errorRate, p95Ms, poolPct).</param>
/// <param name="Post">Post-deploy numbers.</param>
/// <param name="Reason">Human-readable reason.</param>
public sealed record VerificationResult(
    VerificationResultKind Result,
    IReadOnlyDictionary<string, double> Baseline,
    IReadOnlyDictionary<string, double> Post,
    string Reason);
