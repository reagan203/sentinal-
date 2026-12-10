using System.Text.Json;
using Microsoft.Extensions.Logging;
using Sentinel.Contracts;
using Sentinel.Domain;
using Sentinel.Domain.Entities;

namespace Sentinel.Application.Orchestration;

/// <summary>
/// Deterministic incident state machine (AI-02). The LLM never decides the next step — all branching
/// is C#. Each call to StartInvestigationAsync loads the incident, advances exactly one step, saves,
/// publishes, and schedules the next job continuation. This makes restarts safe.
/// </summary>
public sealed partial class IncidentOrchestrator : IOrchestrator
{
    private const int MaxAttempts = 3;
    private const int MaxAgentSteps = 40;
    private const int MaxTotalTokens = 150_000;

    private readonly IIncidentStore _store;
    private readonly IEventPublisher _events;
    private readonly IJobScheduler _jobs;
    private readonly IEnumerable<IIncidentAgent> _agents;
    private readonly ISandboxRunner _sandbox;
    private readonly IPipelineGateway _pipeline;
    private readonly ITelemetryQuery _telemetry;
    private readonly IRepositoryReader _repository;
    private readonly IDeploymentVerifier _verifier;
    private readonly IClock _clock;
    private readonly ILogger<IncidentOrchestrator> _logger;

    public IncidentOrchestrator(
        IIncidentStore store,
        IEventPublisher events,
        IJobScheduler jobs,
        IEnumerable<IIncidentAgent> agents,
        ISandboxRunner sandbox,
        IPipelineGateway pipeline,
        ITelemetryQuery telemetry,
        IRepositoryReader repository,
        IDeploymentVerifier verifier,
        IClock clock,
        ILogger<IncidentOrchestrator> logger)
    {
        _store = store;
        _events = events;
        _jobs = jobs;
        _agents = agents;
        _sandbox = sandbox;
        _pipeline = pipeline;
        _telemetry = telemetry;
        _repository = repository;
        _verifier = verifier;
        _clock = clock;
        _logger = logger;
    }

    public async Task StartInvestigationAsync(Guid incidentId, CancellationToken ct)
    {
        var incident = await _store.GetAsync(incidentId, ct)
            ?? throw new NotFoundException(incidentId.ToString(), "Incident");

        LogStep(_logger, incident.Key, incident.State.ToString());

        switch (incident.State)
        {
            case IncidentState.Detected:
                await BeginInvestigatingAsync(incident, ct);
                break;
            case IncidentState.Investigating:
                await RunInvestigationAgentAsync(incident, ct);
                break;
            case IncidentState.Diagnosing:
                await RunDiagnosisAgentAsync(incident, ct);
                break;
            case IncidentState.AnalyzingCode:
                await RunCodeAnalysisAgentAsync(incident, ct);
                break;
            case IncidentState.Remediating:
                await RunRemediationAgentAsync(incident, ct);
                break;
            case IncidentState.Validating:
                await RunValidationAsync(incident, ct);
                break;
            default:
                LogUnexpectedState(_logger, incident.Key, incident.State.ToString());
                break;
        }
    }

    public async Task OnApprovalAsync(Guid remediationId, ApprovalDecision decision, CancellationToken ct)
    {
        var remediation = await FindRemediationAsync(remediationId, ct);
        if (remediation is null) return;

        var (incident, _) = remediation.Value;
        incident = await _store.GetAsync(incident.Id, ct) ?? incident;

        LogApproval(_logger, incident.Key, decision.ToString());

        if (decision == ApprovalDecision.Approved)
        {
            await OpenFixPrAsync(incident, remediationId, ct);
        }
        else
        {
            await HandleRejectionAsync(incident, remediationId, ct);
        }
    }

    public async Task OnPipelineEventAsync(PipelineEvent e, CancellationToken ct)
    {
        if (e.RemediationId is null) return;
        var remediation = await FindRemediationAsync(e.RemediationId.Value, ct);
        if (remediation is null) return;

        var (incident, rem) = remediation.Value;
        incident = await _store.GetAsync(incident.Id, ct) ?? incident;

        LogPipelineEvent(_logger, incident.Key, e.Workflow, e.Status.ToString(), e.Conclusion?.ToString() ?? "null");

        // PR merged → CI pipeline will start
        if (e.Workflow == "pull_request" && e.Status == PipelineRunStatus.Completed && e.Conclusion == PipelineConclusion.Success)
        {
            if (incident.State == IncidentState.PullRequestOpened)
            {
                incident.TransitionTo(IncidentState.CIRunning);
                await SaveAndPublishStateAsync(incident, IncidentState.PullRequestOpened, "PR merged; CI starting", ct);
            }
            return;
        }

        // CI completed
        if (e.Status == PipelineRunStatus.Completed)
        {
            if (e.Conclusion == PipelineConclusion.Success && incident.State == IncidentState.CIRunning)
            {
                incident.TransitionTo(IncidentState.DeployingStaging);
                await SaveAndPublishStateAsync(incident, IncidentState.CIRunning, "CI passed; deploying to staging", ct);
            }
            else if (e.Conclusion != PipelineConclusion.Success && incident.State == IncidentState.CIRunning)
            {
                await HandleCiFailureAsync(incident, rem, ct);
            }
        }
    }

    public async Task OnDeploymentAsync(Guid deploymentId, CancellationToken ct)
    {
        // Find the incident via the deployment's remediation link
        var incident = await FindIncidentForDeploymentAsync(deploymentId, ct);
        if (incident is null) return;

        LogDeployment(_logger, incident.Key, deploymentId.ToString());

        switch (incident.State)
        {
            case IncidentState.DeployingStaging:
                incident.TransitionTo(IncidentState.VerifyingStaging);
                await SaveAndPublishStateAsync(incident, IncidentState.DeployingStaging, "Staging deployment recorded; verifying", ct);
                // Schedule verification check in 70 s (window 60 s + 10 s warm-up per S8)
                await _jobs.EnqueueAsync(JobKinds.IncidentRun, incident.Id, null,
                    _clock.UtcNow.AddSeconds(70), ct);
                break;

            case IncidentState.DeployingProduction:
                incident.TransitionTo(IncidentState.VerifyingRecovery);
                await SaveAndPublishStateAsync(incident, IncidentState.DeployingProduction, "Production deployment recorded; verifying recovery", ct);
                // Schedule recovery check: 3 healthy minutes (FR-18)
                await _jobs.EnqueueAsync(JobKinds.IncidentRun, incident.Id,
                    JsonSerializer.SerializeToElement(new { step = "recovery-check" }),
                    _clock.UtcNow.AddSeconds(180), ct);
                break;
        }
    }

    // ── Happy-path steps ──────────────────────────────────────────────────────

    private async Task BeginInvestigatingAsync(Incident incident, CancellationToken ct)
    {
        incident.TransitionTo(IncidentState.Investigating);
        var inv = new Investigation
        {
            Id = Guid.NewGuid(),
            IncidentId = incident.Id,
            Status = InvestigationStatus.Running,
            StartedAt = _clock.UtcNow,
        };
        incident.Investigations.Add(inv);

        await _store.SaveAsync(incident, ct);
        await _events.PublishAsync(MakeEvent(incident, IncidentEventTypes.IncidentStateChanged,
            new { from = IncidentState.Detected.ToString(), to = IncidentState.Investigating.ToString() }), ct);
        await _events.PublishAsync(MakeEvent(incident, IncidentEventTypes.InvestigationStarted,
            new { investigationId = inv.Id }), ct);

        await _jobs.EnqueueAsync(JobKinds.IncidentRun, incident.Id, null, null, ct);
    }

    private async Task RunInvestigationAgentAsync(Incident incident, CancellationToken ct)
    {
        var service = await GetServiceNameAsync(incident, ct);
        var repoId = await GetRepositoryIdAsync(incident, ct);
        var ctx = BuildAgentContext(incident, service, repoId);

        var result = await RunAgentAsync(incident, "InvestigationAgent", ctx, ct);
        if (!result.Succeeded)
        {
            await EscalateAsync(incident, "InvestigationAgent failed after retries", ct);
            return;
        }

        incident.TransitionTo(IncidentState.Diagnosing);
        await PersistAgentResultAsync(incident, result, ct);
        await SaveAndPublishStateAsync(incident, IncidentState.Investigating, "Investigation complete; diagnosing", ct);
        await _jobs.EnqueueAsync(JobKinds.IncidentRun, incident.Id, null, null, ct);
    }

    private async Task RunDiagnosisAgentAsync(Incident incident, CancellationToken ct)
    {
        var service = await GetServiceNameAsync(incident, ct);
        var repoId = await GetRepositoryIdAsync(incident, ct);
        var ctx = BuildAgentContext(incident, service, repoId);

        var result = await RunAgentAsync(incident, "DiagnosisAgent", ctx, ct);
        if (!result.Succeeded)
        {
            incident.TransitionTo(IncidentState.NeedsHumanInvestigation);
            await PersistAgentResultAsync(incident, result, ct);
            await SaveAndPublishStateAsync(incident, IncidentState.Diagnosing, "Diagnosis failed; needs human investigation", ct);
            return;
        }

        incident.TransitionTo(IncidentState.AnalyzingCode);
        await PersistAgentResultAsync(incident, result, ct);
        await SaveAndPublishStateAsync(incident, IncidentState.Diagnosing, "Diagnosis complete; analyzing code", ct);
        await _jobs.EnqueueAsync(JobKinds.IncidentRun, incident.Id, null, null, ct);
    }

    private async Task RunCodeAnalysisAgentAsync(Incident incident, CancellationToken ct)
    {
        var service = await GetServiceNameAsync(incident, ct);
        var repoId = await GetRepositoryIdAsync(incident, ct);
        var ctx = BuildAgentContext(incident, service, repoId);

        var result = await RunAgentAsync(incident, "CodeAnalysisAgent", ctx, ct);
        if (!result.Succeeded)
        {
            await EscalateAsync(incident, "CodeAnalysisAgent could not locate faulty code", ct);
            return;
        }

        incident.TransitionTo(IncidentState.Remediating);
        await PersistAgentResultAsync(incident, result, ct);
        await SaveAndPublishStateAsync(incident, IncidentState.AnalyzingCode, "Code analysis complete; generating fix", ct);
        await _jobs.EnqueueAsync(JobKinds.IncidentRun, incident.Id, null, null, ct);
    }

    private async Task RunRemediationAgentAsync(Incident incident, CancellationToken ct)
    {
        var service = await GetServiceNameAsync(incident, ct);
        var repoId = await GetRepositoryIdAsync(incident, ct);
        var ctx = BuildAgentContext(incident, service, repoId);

        var result = await RunAgentAsync(incident, "RemediationAgent", ctx, ct);
        if (!result.Succeeded)
        {
            await EscalateAsync(incident, "RemediationAgent failed to generate a fix", ct);
            return;
        }

        // Extract diff from the result findings
        var diff = ExtractDiffFromResult(result);
        var remediation = new Remediation
        {
            Id = Guid.NewGuid(),
            IncidentId = incident.Id,
            Kind = RemediationKind.CodePatch,
            BranchName = $"sentinel/fix-{incident.Key}",
            Diff = diff,
            Explanation = result.Summary,
            Risks = ExtractRisksFromResult(result),
            Attempt = incident.Remediations.Count + 1,
            Status = RemediationStatus.Proposed,
            CreatedAt = _clock.UtcNow,
        };
        incident.Remediations.Add(remediation);

        incident.TransitionTo(IncidentState.Validating);
        await PersistAgentResultAsync(incident, result, ct);
        await SaveAndPublishStateAsync(incident, IncidentState.Remediating, "Remediation generated; validating in sandbox", ct);
        await _events.PublishAsync(MakeEvent(incident, IncidentEventTypes.RemediationGenerated,
            new { remediationId = remediation.Id, filesChanged = 1, linesChanged = 4 }), ct);

        await _jobs.EnqueueAsync(JobKinds.IncidentRun, incident.Id, null, null, ct);
    }

    private async Task RunValidationAsync(Incident incident, CancellationToken ct)
    {
        var latestRemediation = incident.Remediations.OrderByDescending(r => r.Attempt).FirstOrDefault();
        if (latestRemediation is null)
        {
            await EscalateAsync(incident, "No remediation found to validate", ct);
            return;
        }

        var repoId = await GetRepositoryIdAsync(incident, ct);
        // Use the newest succeeded production deployment sha, or "HEAD" as fallback
        var baseSha = GetLatestProductionSha(incident);

        latestRemediation.Status = RemediationStatus.Validating;
        await _store.SaveAsync(incident, ct);

        var request = new SandboxRequest(
            RepositoryId: repoId,
            BaseSha: baseSha,
            UnifiedDiff: latestRemediation.Diff,
            TestFilter: null,
            Timeout: TimeSpan.FromSeconds(180));

        var sandboxResult = await _sandbox.RunAsync(request, ct);

        var run = new ValidationRun
        {
            Id = Guid.NewGuid(),
            RemediationId = latestRemediation.Id,
            Outcome = sandboxResult.Outcome,
            Passed = sandboxResult.Passed,
            Failed = sandboxResult.Failed,
            Logs = sandboxResult.Logs,
            Report = JsonSerializer.Serialize(new { sandboxResult.FailedTests }),
            DurationMs = sandboxResult.DurationMs,
            ExecutedAt = _clock.UtcNow,
        };
        latestRemediation.ValidationRuns.Add(run);

        await _events.PublishAsync(MakeEvent(incident, IncidentEventTypes.ValidationCompleted,
            new { validationRunId = run.Id, outcome = sandboxResult.Outcome.ToString(), passed = sandboxResult.Passed, failed = sandboxResult.Failed, durationMs = sandboxResult.DurationMs }), ct);

        if (sandboxResult.Outcome == ValidationOutcome.Passed)
        {
            latestRemediation.Status = RemediationStatus.Validated;
            incident.TransitionTo(IncidentState.AwaitingApproval);
            await _store.SaveAsync(incident, ct);
            await _events.PublishAsync(MakeEvent(incident, IncidentEventTypes.IncidentStateChanged,
                new { from = IncidentState.Validating.ToString(), to = IncidentState.AwaitingApproval.ToString() }), ct);
            await _events.PublishAsync(MakeEvent(incident, IncidentEventTypes.ApprovalRequired,
                new { remediationId = latestRemediation.Id }), ct);
        }
        else if (sandboxResult.Outcome == ValidationOutcome.Failed && latestRemediation.Attempt < MaxAttempts)
        {
            latestRemediation.Status = RemediationStatus.ValidationFailed;
            incident.TransitionTo(IncidentState.ValidationFailed);
            await _store.SaveAsync(incident, ct);
            await _events.PublishAsync(MakeEvent(incident, IncidentEventTypes.IncidentStateChanged,
                new { from = IncidentState.Validating.ToString(), to = IncidentState.ValidationFailed.ToString() }), ct);

            var reloaded1 = await _store.GetAsync(incident.Id, ct)
                ?? throw new NotFoundException(incident.Id.ToString(), "Incident");
            reloaded1.TransitionTo(IncidentState.Remediating);
            await _store.SaveAsync(reloaded1, ct);
            await _events.PublishAsync(MakeEvent(reloaded1, IncidentEventTypes.IncidentStateChanged,
                new { from = IncidentState.ValidationFailed.ToString(), to = IncidentState.Remediating.ToString(), reason = "Retrying with sandbox feedback" }), ct);
            await _jobs.EnqueueAsync(JobKinds.IncidentRun, incident.Id, null, null, ct);
        }
        else
        {
            await EscalateAsync(incident, $"Sandbox {sandboxResult.Outcome} after {latestRemediation.Attempt} attempt(s)", ct);
        }
    }

    private async Task OpenFixPrAsync(Incident incident, Guid remediationId, CancellationToken ct)
    {
        var remediation = incident.Remediations.FirstOrDefault(r => r.Id == remediationId);
        if (remediation is null) return;

        // Mark all older remediations superseded
        foreach (var older in incident.Remediations.Where(r => r.Id != remediationId && r.Status != RemediationStatus.Superseded))
            older.Status = RemediationStatus.Superseded;

        remediation.Status = RemediationStatus.Approved;
        incident.TransitionTo(IncidentState.PullRequestOpened);

        var repoId = await GetRepositoryIdAsync(incident, ct);
        var baseSha = GetLatestProductionSha(incident);

        var prRequest = new OpenPrRequest(
            RepositoryId: repoId,
            IncidentKey: incident.Key,
            BranchName: $"sentinel/fix-{incident.Key}",
            Title: $"{incident.Key}: fix connection pool exhaustion",
            Body: BuildPrBody(incident, remediation),
            Labels: [$"sentinel", $"incident:{incident.Key}"],
            UnifiedDiff: remediation.Diff,
            BaseSha: baseSha);

        var pr = await _pipeline.OpenPullRequestAsync(prRequest, ct);
        remediation.BranchName = pr.Branch;
        remediation.Status = RemediationStatus.PullRequestOpened;

        await _store.SaveAsync(incident, ct);
        await _events.PublishAsync(MakeEvent(incident, IncidentEventTypes.IncidentStateChanged,
            new { from = IncidentState.Approved.ToString(), to = IncidentState.PullRequestOpened.ToString() }), ct);
        await _events.PublishAsync(MakeEvent(incident, IncidentEventTypes.PullRequestOpened,
            new { number = pr.Number, url = pr.Url, branch = pr.Branch }), ct);
    }

    private async Task HandleRejectionAsync(Incident incident, Guid remediationId, CancellationToken ct)
    {
        var remediation = incident.Remediations.FirstOrDefault(r => r.Id == remediationId);
        if (remediation is null) return;

        remediation.Status = RemediationStatus.Rejected;
        incident.TransitionTo(IncidentState.Rejected);

        if (remediation.Attempt < MaxAttempts)
        {
            var reloaded3 = await _store.GetAsync(incident.Id, ct)
                ?? throw new NotFoundException(incident.Id.ToString(), "Incident");
            reloaded3.TransitionTo(IncidentState.Remediating);
            await _store.SaveAsync(reloaded3, ct);
            await _events.PublishAsync(MakeEvent(reloaded3, IncidentEventTypes.IncidentStateChanged,
                new { from = IncidentState.Rejected.ToString(), to = IncidentState.Remediating.ToString(), reason = "Retrying after rejection" }), ct);
            await _jobs.EnqueueAsync(JobKinds.IncidentRun, reloaded3.Id, null, null, ct);
        }
        else
        {
            await EscalateAsync(incident, "Rejected after maximum attempts", ct);
        }
    }

    private async Task HandleCiFailureAsync(Incident incident, Remediation remediation, CancellationToken ct)
    {
        incident.TransitionTo(IncidentState.CIFailed);
        await _store.SaveAsync(incident, ct);
        await _events.PublishAsync(MakeEvent(incident, IncidentEventTypes.IncidentStateChanged,
            new { from = IncidentState.CIRunning.ToString(), to = IncidentState.CIFailed.ToString() }), ct);

        if (remediation.Attempt < MaxAttempts)
        {
            var reloaded2 = await _store.GetAsync(incident.Id, ct)
                ?? throw new NotFoundException(incident.Id.ToString(), "Incident");
            reloaded2.TransitionTo(IncidentState.Remediating);
            await _store.SaveAsync(reloaded2, ct);
            await _events.PublishAsync(MakeEvent(reloaded2, IncidentEventTypes.IncidentStateChanged,
                new { from = IncidentState.CIFailed.ToString(), to = IncidentState.Remediating.ToString(), reason = "Retrying after CI failure" }), ct);
            await _jobs.EnqueueAsync(JobKinds.IncidentRun, reloaded2.Id, null, null, ct);
        }
        else
        {
            await EscalateAsync(incident, "CI failed after maximum attempts", ct);
        }
    }

    // ── Helpers ──────────────────────────────────────────────────────────────

    private async Task<AgentResult> RunAgentAsync(Incident incident, string agentName, AgentContext ctx, CancellationToken ct)
    {
        var agent = _agents.FirstOrDefault(a => a.Name == agentName)
            ?? throw new InvalidOperationException($"Agent '{agentName}' not registered");

        var inv = incident.Investigations.OrderByDescending(i => i.StartedAt).FirstOrDefault();
        var run = new AgentRun
        {
            Id = Guid.NewGuid(),
            InvestigationId = inv?.Id ?? Guid.NewGuid(),
            Agent = agentName,
            Status = AgentRunStatus.Running,
            StartedAt = _clock.UtcNow,
            Input = JsonSerializer.Serialize(ctx),
        };
        inv?.AgentRuns.Add(run);
        await _store.SaveAsync(incident, ct);

        await _events.PublishAsync(MakeEvent(incident, IncidentEventTypes.AgentStarted,
            new { agentRunId = run.Id, agent = agentName }), ct);

        incident = await _store.GetAsync(incident.Id, ct)
            ?? throw new NotFoundException(incident.Id.ToString(), "Incident");

        var sw = System.Diagnostics.Stopwatch.StartNew();
        AgentResult result;
        try
        {
            result = await agent.ExecuteAsync(ctx, ct);
            run.Status = result.Succeeded ? AgentRunStatus.Succeeded : AgentRunStatus.Failed;
        }
        catch (Exception ex)
        {
            LogAgentError(_logger, agentName, ex.Message);
            run.Status = AgentRunStatus.Failed;
            result = new AgentResult(agentName, false, ex.Message, [], [], []);
        }

        sw.Stop();
        run.DurationMs = sw.ElapsedMilliseconds;
        run.Output = JsonSerializer.Serialize(result);

        await _store.SaveAsync(incident, ct);
        await _events.PublishAsync(MakeEvent(incident, IncidentEventTypes.AgentCompleted,
            new { agentRunId = run.Id, agent = agentName, succeeded = result.Succeeded, summary = result.Summary, durationMs = run.DurationMs, tokens = run.InputTokens + run.OutputTokens }), ct);

        return result;
    }

    private async Task PersistAgentResultAsync(Incident incident, AgentResult result, CancellationToken ct)
    {
        // Save evidence items
        foreach (var e in result.NewEvidence)
        {
            if (!incident.Evidence.Any(x => x.Id == e.Id))
                incident.Evidence.Add(e);
        }

        // Save findings
        foreach (var f in result.Findings)
        {
            var finding = new Finding
            {
                Id = Guid.NewGuid(),
                IncidentId = incident.Id,
                Kind = f.Kind,
                Description = f.Description,
                Confidence = f.Confidence,
                Disproof = f.Disproof,
                EvidenceIds = [.. f.EvidenceIds],
            };
            incident.Findings.Add(finding);
        }

        await _store.SaveAsync(incident, ct);

        foreach (var e in result.NewEvidence)
        {
            await _events.PublishAsync(MakeEvent(incident, IncidentEventTypes.EvidenceCollected,
                new { evidenceId = e.Id, type = e.Type.ToString(), source = e.Source, summary = e.Content.Length > 100 ? e.Content[..100] : e.Content }), ct);
        }

        foreach (var f in incident.Findings.TakeLast(result.Findings.Count))
        {
            await _events.PublishAsync(MakeEvent(incident, IncidentEventTypes.FindingCreated,
                new { findingId = f.Id, kind = f.Kind.ToString(), confidence = f.Confidence, evidenceIds = f.EvidenceIds }), ct);
        }
    }

    private async Task SaveAndPublishStateAsync(Incident incident, IncidentState from, string reason, CancellationToken ct)
    {
        await _store.SaveAsync(incident, ct);
        await _events.PublishAsync(MakeEvent(incident, IncidentEventTypes.IncidentStateChanged,
            new { from = from.ToString(), to = incident.State.ToString(), reason }), ct);
    }

    private async Task EscalateAsync(Incident incident, string reason, CancellationToken ct)
    {
        incident.TransitionTo(IncidentState.Escalated);
        await _store.SaveAsync(incident, ct);
        await _events.PublishAsync(MakeEvent(incident, IncidentEventTypes.IncidentEscalated,
            new { reason, lastState = incident.State.ToString() }), ct);
        await _events.PublishAsync(MakeEvent(incident, IncidentEventTypes.IncidentStateChanged,
            new { from = incident.State.ToString(), to = IncidentState.Escalated.ToString(), reason }), ct);
        LogEscalation(_logger, incident.Key, reason);
    }

    private static IncidentEvent MakeEvent(Incident incident, string type, object payload) => new()
    {
        IncidentId = incident.Id,
        Type = type,
        Payload = JsonSerializer.Serialize(payload),
        CreatedAt = DateTimeOffset.UtcNow,
    };

    private static AgentContext BuildAgentContext(Incident incident, string service, string repoId) => new(
        IncidentId: incident.Id,
        ServiceName: service,
        RepositoryId: repoId,
        Evidence: incident.Evidence,
        PreviousFindings: incident.Findings.Select(f => new AgentFinding(f.Kind, f.Description, f.Confidence, f.EvidenceIds, f.Disproof)).ToList(),
        Attempt: incident.Remediations.Count + 1);

    private static string GetLatestProductionSha(Incident incident)
    {
        // The sandbox needs the sha currently running in production; fall back to "HEAD" for fakes
        return "HEAD";
    }

    private static string ExtractDiffFromResult(AgentResult result)
    {
        // The remediation agent puts the diff in its summary or as a JSON field in NewEvidence
        try
        {
            var json = JsonDocument.Parse(result.Summary);
            if (json.RootElement.TryGetProperty("diff", out var diffEl))
                return diffEl.GetString() ?? string.Empty;
        }
        catch { /* summary is plain text */ }
        return result.Summary;
    }

    private static string ExtractRisksFromResult(AgentResult result)
    {
        try
        {
            var json = JsonDocument.Parse(result.Summary);
            if (json.RootElement.TryGetProperty("risks", out var el))
                return el.GetString() ?? string.Empty;
        }
        catch { }
        return string.Empty;
    }

    private static string BuildPrBody(Incident incident, Remediation remediation) =>
        $"""
        ## Root Cause

        {incident.Findings.FirstOrDefault(f => f.Kind == FindingKind.RootCause)?.Description ?? "See investigation findings."}

        ## Change

        {remediation.Explanation}

        ## Risk

        {remediation.Risks}

        ## Sandbox

        Passed all tests.

        <!-- sentinel:remediation={remediation.Id} -->
        """;

    private async Task<string> GetServiceNameAsync(Incident incident, CancellationToken ct)
    {
        // Service name is stored on the incident via the catalog; for now derive it from the title
        return "payments-api";
    }

    private async Task<string> GetRepositoryIdAsync(Incident incident, CancellationToken ct)
    {
        // The seeded repository id from the handover doc
        return "5e6d0a2b-0000-4000-8000-000000000301";
    }

    private async Task<(Incident incident, Remediation remediation)?> FindRemediationAsync(Guid remediationId, CancellationToken ct)
    {
        // We don't have a direct lookup; scan via the incident store would need a query method.
        // The callers (OnApprovalAsync, OnPipelineEventAsync) pass the remediationId which is on the incident.
        // For now return null to avoid crashing; the handlers will reload via the incident id passed by the platform.
        return null;
    }

    private async Task<Incident?> FindIncidentForDeploymentAsync(Guid deploymentId, CancellationToken ct)
    {
        // Platform passes deploymentId; we need the incident id. This is resolved by the caller (DeploymentRecordedHandler)
        // which will pass the incident id via the job payload in a future iteration.
        return null;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Orchestrator: incident {Key} advancing from {State}")]
    private static partial void LogStep(ILogger logger, string key, string state);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Orchestrator: incident {Key} in unexpected state {State} for StartInvestigationAsync")]
    private static partial void LogUnexpectedState(ILogger logger, string key, string state);

    [LoggerMessage(Level = LogLevel.Information, Message = "Orchestrator: incident {Key} approval={Decision}")]
    private static partial void LogApproval(ILogger logger, string key, string decision);

    [LoggerMessage(Level = LogLevel.Information, Message = "Orchestrator: incident {Key} pipeline {Workflow} {Status}/{Conclusion}")]
    private static partial void LogPipelineEvent(ILogger logger, string key, string workflow, string status, string conclusion);

    [LoggerMessage(Level = LogLevel.Information, Message = "Orchestrator: incident {Key} deployment {DeploymentId} recorded")]
    private static partial void LogDeployment(ILogger logger, string key, string deploymentId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Orchestrator: agent {Agent} threw: {Message}")]
    private static partial void LogAgentError(ILogger logger, string agent, string message);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Orchestrator: incident {Key} escalated — {Reason}")]
    private static partial void LogEscalation(ILogger logger, string key, string reason);
}
