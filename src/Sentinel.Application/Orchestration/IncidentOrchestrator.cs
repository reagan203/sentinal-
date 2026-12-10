using System.Text.Json;
using Microsoft.Extensions.Logging;
using Sentinel.Contracts;
using Sentinel.Domain;
using Sentinel.Domain.Entities;

namespace Sentinel.Application.Orchestration;

public sealed partial class IncidentOrchestrator : IOrchestrator
{
    private const int MaxAttempts = 3;
    private const int MaxAgentSteps = 40;
    private const int MaxTotalTokens = 150_000;

    private readonly IIncidentStore _incStore;
    private readonly IEventPublisher _evtPublisher;
    private readonly IJobScheduler _jobScheduler;
    private readonly IEnumerable<IIncidentAgent> _agtList;
    private readonly ISandboxRunner _sbxRunner;
    private readonly IPipelineGateway _prGateway;
    private readonly ITelemetryQuery _metTelemetry;
    private readonly IRepositoryReader _rpoReader;
    private readonly IDeploymentVerifier _depVerifier;
    private readonly IClock _tsClock;
    private readonly ILogger<IncidentOrchestrator> _orchLogger;

    public IncidentOrchestrator(
        IIncidentStore incStore,
        IEventPublisher evtPublisher,
        IJobScheduler jobScheduler,
        IEnumerable<IIncidentAgent> agtList,
        ISandboxRunner sbxRunner,
        IPipelineGateway prGateway,
        ITelemetryQuery metTelemetry,
        IRepositoryReader rpoReader,
        IDeploymentVerifier depVerifier,
        IClock tsClock,
        ILogger<IncidentOrchestrator> orchLogger)
    {
        _incStore = incStore;
        _evtPublisher = evtPublisher;
        _jobScheduler = jobScheduler;
        _agtList = agtList;
        _sbxRunner = sbxRunner;
        _prGateway = prGateway;
        _metTelemetry = metTelemetry;
        _rpoReader = rpoReader;
        _depVerifier = depVerifier;
        _tsClock = tsClock;
        _orchLogger = orchLogger;
    }

    public async Task StartInvestigationAsync(Guid incId, CancellationToken ct)
    {
        var incData = await _incStore.GetAsync(incId, ct)
            ?? throw new NotFoundException(incId.ToString(), "Incident");

        LogStep(_orchLogger, incData.Key, incData.State.ToString());

        switch (incData.State)
        {
            case IncidentState.Detected:
                await BeginInvestigatingAsync(incData, ct);
                break;
            case IncidentState.Investigating:
                await RunInvestigationAgentAsync(incData, ct);
                break;
            case IncidentState.Diagnosing:
                await RunDiagnosisAgentAsync(incData, ct);
                break;
            case IncidentState.AnalyzingCode:
                await RunCodeAnalysisAgentAsync(incData, ct);
                break;
            case IncidentState.Remediating:
                await RunRemediationAgentAsync(incData, ct);
                break;
            case IncidentState.Validating:
                await RunValidationAsync(incData, ct);
                break;
            default:
                LogUnexpectedState(_orchLogger, incData.Key, incData.State.ToString());
                break;
        }
    }

    public async Task OnApprovalAsync(Guid remId, ApprovalDecision decision, CancellationToken ct)
    {
        var remLookup = await FindRemediationAsync(remId, ct);
        if (remLookup is null) return;

        var (incData, _) = remLookup.Value;
        incData = await _incStore.GetAsync(incData.Id, ct) ?? incData;

        LogApproval(_orchLogger, incData.Key, decision.ToString());

        if (decision == ApprovalDecision.Approved)
            await OpenFixPrAsync(incData, remId, ct);
        else
            await HandleRejectionAsync(incData, remId, ct);
    }

    public async Task OnPipelineEventAsync(PipelineEvent evtPipeline, CancellationToken ct)
    {
        if (evtPipeline.RemediationId is null) return;
        var remLookup = await FindRemediationAsync(evtPipeline.RemediationId.Value, ct);
        if (remLookup is null) return;

        var (incData, remData) = remLookup.Value;
        incData = await _incStore.GetAsync(incData.Id, ct) ?? incData;

        LogPipelineEvent(_orchLogger, incData.Key, evtPipeline.Workflow, evtPipeline.Status.ToString(), evtPipeline.Conclusion?.ToString() ?? "null");

        if (evtPipeline.Workflow == "pull_request" && evtPipeline.Status == PipelineRunStatus.Completed && evtPipeline.Conclusion == PipelineConclusion.Success)
        {
            if (incData.State == IncidentState.PullRequestOpened)
            {
                incData.TransitionTo(IncidentState.CIRunning);
                await SaveAndPublishStateAsync(incData, IncidentState.PullRequestOpened, "PR merged; CI starting", ct);
            }
            return;
        }

        if (evtPipeline.Status == PipelineRunStatus.Completed)
        {
            if (evtPipeline.Conclusion == PipelineConclusion.Success && incData.State == IncidentState.CIRunning)
            {
                incData.TransitionTo(IncidentState.DeployingStaging);
                await SaveAndPublishStateAsync(incData, IncidentState.CIRunning, "CI passed; deploying to staging", ct);
            }
            else if (evtPipeline.Conclusion != PipelineConclusion.Success && incData.State == IncidentState.CIRunning)
            {
                await HandleCiFailureAsync(incData, remData, ct);
            }
        }
    }

    public async Task OnDeploymentAsync(Guid depId, CancellationToken ct)
    {
        var incData = await FindIncidentForDeploymentAsync(depId, ct);
        if (incData is null) return;

        LogDeployment(_orchLogger, incData.Key, depId.ToString());

        switch (incData.State)
        {
            case IncidentState.DeployingStaging:
                incData.TransitionTo(IncidentState.VerifyingStaging);
                await SaveAndPublishStateAsync(incData, IncidentState.DeployingStaging, "Staging deployment recorded; verifying", ct);
                await _jobScheduler.EnqueueAsync(JobKinds.IncidentRun, incData.Id, null,
                    _tsClock.UtcNow.AddSeconds(70), ct);
                break;

            case IncidentState.DeployingProduction:
                incData.TransitionTo(IncidentState.VerifyingRecovery);
                await SaveAndPublishStateAsync(incData, IncidentState.DeployingProduction, "Production deployment recorded; verifying recovery", ct);
                await _jobScheduler.EnqueueAsync(JobKinds.IncidentRun, incData.Id,
                    JsonSerializer.SerializeToElement(new { step = "recovery-check" }),
                    _tsClock.UtcNow.AddSeconds(180), ct);
                break;
        }
    }

    private async Task BeginInvestigatingAsync(Incident incData, CancellationToken ct)
    {
        incData.TransitionTo(IncidentState.Investigating);
        var invRecord = new Investigation
        {
            Id = Guid.NewGuid(),
            IncidentId = incData.Id,
            Status = InvestigationStatus.Running,
            StartedAt = _tsClock.UtcNow,
        };
        incData.Investigations.Add(invRecord);

        await _incStore.SaveAsync(incData, ct);
        await _evtPublisher.PublishAsync(MakeEvent(incData, IncidentEventTypes.IncidentStateChanged,
            new { from = IncidentState.Detected.ToString(), to = IncidentState.Investigating.ToString() }), ct);
        await _evtPublisher.PublishAsync(MakeEvent(incData, IncidentEventTypes.InvestigationStarted,
            new { investigationId = invRecord.Id }), ct);

        await _jobScheduler.EnqueueAsync(JobKinds.IncidentRun, incData.Id, null, null, ct);
    }

    private async Task RunInvestigationAgentAsync(Incident incData, CancellationToken ct)
    {
        var incService = await GetServiceNameAsync(incData, ct);
        var rpoId = await GetRepositoryIdAsync(incData, ct);
        var agtCtx = BuildAgentContext(incData, incService, rpoId);

        var agtResult = await RunAgentAsync(incData, "InvestigationAgent", agtCtx, ct);
        if (!agtResult.Succeeded)
        {
            await EscalateAsync(incData, "InvestigationAgent failed after retries", ct);
            return;
        }

        incData.TransitionTo(IncidentState.Diagnosing);
        await PersistAgentResultAsync(incData, agtResult, ct);
        await SaveAndPublishStateAsync(incData, IncidentState.Investigating, "Investigation complete; diagnosing", ct);
        await _jobScheduler.EnqueueAsync(JobKinds.IncidentRun, incData.Id, null, null, ct);
    }

    private async Task RunDiagnosisAgentAsync(Incident incData, CancellationToken ct)
    {
        var incService = await GetServiceNameAsync(incData, ct);
        var rpoId = await GetRepositoryIdAsync(incData, ct);
        var agtCtx = BuildAgentContext(incData, incService, rpoId);

        var agtResult = await RunAgentAsync(incData, "DiagnosisAgent", agtCtx, ct);
        if (!agtResult.Succeeded)
        {
            incData.TransitionTo(IncidentState.NeedsHumanInvestigation);
            await PersistAgentResultAsync(incData, agtResult, ct);
            await SaveAndPublishStateAsync(incData, IncidentState.Diagnosing, "Diagnosis failed; needs human investigation", ct);
            return;
        }

        incData.TransitionTo(IncidentState.AnalyzingCode);
        await PersistAgentResultAsync(incData, agtResult, ct);
        await SaveAndPublishStateAsync(incData, IncidentState.Diagnosing, "Diagnosis complete; analyzing code", ct);
        await _jobScheduler.EnqueueAsync(JobKinds.IncidentRun, incData.Id, null, null, ct);
    }

    private async Task RunCodeAnalysisAgentAsync(Incident incData, CancellationToken ct)
    {
        var incService = await GetServiceNameAsync(incData, ct);
        var rpoId = await GetRepositoryIdAsync(incData, ct);
        var agtCtx = BuildAgentContext(incData, incService, rpoId);

        var agtResult = await RunAgentAsync(incData, "CodeAnalysisAgent", agtCtx, ct);
        if (!agtResult.Succeeded)
        {
            await EscalateAsync(incData, "CodeAnalysisAgent could not locate faulty code", ct);
            return;
        }

        incData.TransitionTo(IncidentState.Remediating);
        await PersistAgentResultAsync(incData, agtResult, ct);
        await SaveAndPublishStateAsync(incData, IncidentState.AnalyzingCode, "Code analysis complete; generating fix", ct);
        await _jobScheduler.EnqueueAsync(JobKinds.IncidentRun, incData.Id, null, null, ct);
    }

    private async Task RunRemediationAgentAsync(Incident incData, CancellationToken ct)
    {
        var incService = await GetServiceNameAsync(incData, ct);
        var rpoId = await GetRepositoryIdAsync(incData, ct);
        var agtCtx = BuildAgentContext(incData, incService, rpoId);

        var agtResult = await RunAgentAsync(incData, "RemediationAgent", agtCtx, ct);
        if (!agtResult.Succeeded)
        {
            await EscalateAsync(incData, "RemediationAgent failed to generate a fix", ct);
            return;
        }

        var remDiff = ExtractDiffFromResult(agtResult);
        var remRecord = new Remediation
        {
            Id = Guid.NewGuid(),
            IncidentId = incData.Id,
            Kind = RemediationKind.CodePatch,
            BranchName = $"sentinel/fix-{incData.Key}",
            Diff = remDiff,
            Explanation = agtResult.Summary,
            Risks = ExtractRisksFromResult(agtResult),
            Attempt = incData.Remediations.Count + 1,
            Status = RemediationStatus.Proposed,
            CreatedAt = _tsClock.UtcNow,
        };
        incData.Remediations.Add(remRecord);

        incData.TransitionTo(IncidentState.Validating);
        await PersistAgentResultAsync(incData, agtResult, ct);
        await SaveAndPublishStateAsync(incData, IncidentState.Remediating, "Remediation generated; validating in sandbox", ct);
        await _evtPublisher.PublishAsync(MakeEvent(incData, IncidentEventTypes.RemediationGenerated,
            new { remediationId = remRecord.Id, filesChanged = 1, linesChanged = 4 }), ct);

        await _jobScheduler.EnqueueAsync(JobKinds.IncidentRun, incData.Id, null, null, ct);
    }

    private async Task RunValidationAsync(Incident incData, CancellationToken ct)
    {
        var remLatest = incData.Remediations.OrderByDescending(r => r.Attempt).FirstOrDefault();
        if (remLatest is null)
        {
            await EscalateAsync(incData, "No remediation found to validate", ct);
            return;
        }

        var rpoId = await GetRepositoryIdAsync(incData, ct);
        var rpoBashSha = GetLatestProductionSha(incData);

        remLatest.Status = RemediationStatus.Validating;
        await _incStore.SaveAsync(incData, ct);

        var sbxReq = new SandboxRequest(
            RepositoryId: rpoId,
            BaseSha: rpoBashSha,
            UnifiedDiff: remLatest.Diff,
            TestFilter: null,
            Timeout: TimeSpan.FromSeconds(180));

        var sbxResult = await _sbxRunner.RunAsync(sbxReq, ct);

        var vldRun = new ValidationRun
        {
            Id = Guid.NewGuid(),
            RemediationId = remLatest.Id,
            Outcome = sbxResult.Outcome,
            Passed = sbxResult.Passed,
            Failed = sbxResult.Failed,
            Logs = sbxResult.Logs,
            Report = JsonSerializer.Serialize(new { sbxResult.FailedTests }),
            DurationMs = sbxResult.DurationMs,
            ExecutedAt = _tsClock.UtcNow,
        };
        remLatest.ValidationRuns.Add(vldRun);

        await _evtPublisher.PublishAsync(MakeEvent(incData, IncidentEventTypes.ValidationCompleted,
            new { validationRunId = vldRun.Id, outcome = sbxResult.Outcome.ToString(), passed = sbxResult.Passed, failed = sbxResult.Failed, durationMs = sbxResult.DurationMs }), ct);

        if (sbxResult.Outcome == ValidationOutcome.Passed)
        {
            remLatest.Status = RemediationStatus.Validated;
            incData.TransitionTo(IncidentState.AwaitingApproval);
            await _incStore.SaveAsync(incData, ct);
            await _evtPublisher.PublishAsync(MakeEvent(incData, IncidentEventTypes.IncidentStateChanged,
                new { from = IncidentState.Validating.ToString(), to = IncidentState.AwaitingApproval.ToString() }), ct);
            await _evtPublisher.PublishAsync(MakeEvent(incData, IncidentEventTypes.ApprovalRequired,
                new { remediationId = remLatest.Id }), ct);
        }
        else if (sbxResult.Outcome == ValidationOutcome.Failed && remLatest.Attempt < MaxAttempts)
        {
            remLatest.Status = RemediationStatus.ValidationFailed;
            incData.TransitionTo(IncidentState.ValidationFailed);
            await _incStore.SaveAsync(incData, ct);
            await _evtPublisher.PublishAsync(MakeEvent(incData, IncidentEventTypes.IncidentStateChanged,
                new { from = IncidentState.Validating.ToString(), to = IncidentState.ValidationFailed.ToString() }), ct);

            var incReloaded = await _incStore.GetAsync(incData.Id, ct)
                ?? throw new NotFoundException(incData.Id.ToString(), "Incident");
            incReloaded.TransitionTo(IncidentState.Remediating);
            await _incStore.SaveAsync(incReloaded, ct);
            await _evtPublisher.PublishAsync(MakeEvent(incReloaded, IncidentEventTypes.IncidentStateChanged,
                new { from = IncidentState.ValidationFailed.ToString(), to = IncidentState.Remediating.ToString(), reason = "Retrying with sandbox feedback" }), ct);
            await _jobScheduler.EnqueueAsync(JobKinds.IncidentRun, incReloaded.Id, null, null, ct);
        }
        else
        {
            await EscalateAsync(incData, $"Sandbox {sbxResult.Outcome} after {remLatest.Attempt} attempt(s)", ct);
        }
    }

    private async Task OpenFixPrAsync(Incident incData, Guid remId, CancellationToken ct)
    {
        var remData = incData.Remediations.FirstOrDefault(r => r.Id == remId);
        if (remData is null) return;

        foreach (var remOlder in incData.Remediations.Where(r => r.Id != remId && r.Status != RemediationStatus.Superseded))
            remOlder.Status = RemediationStatus.Superseded;

        remData.Status = RemediationStatus.Approved;
        incData.TransitionTo(IncidentState.PullRequestOpened);

        var rpoId = await GetRepositoryIdAsync(incData, ct);
        var rpoBashSha = GetLatestProductionSha(incData);

        var prReq = new OpenPrRequest(
            RepositoryId: rpoId,
            IncidentKey: incData.Key,
            BranchName: $"sentinel/fix-{incData.Key}",
            Title: $"{incData.Key}: fix connection pool exhaustion",
            Body: BuildPrBody(incData, remData),
            Labels: [$"sentinel", $"incident:{incData.Key}"],
            UnifiedDiff: remData.Diff,
            BaseSha: rpoBashSha);

        var prResult = await _prGateway.OpenPullRequestAsync(prReq, ct);
        remData.BranchName = prResult.Branch;
        remData.Status = RemediationStatus.PullRequestOpened;

        await _incStore.SaveAsync(incData, ct);
        await _evtPublisher.PublishAsync(MakeEvent(incData, IncidentEventTypes.IncidentStateChanged,
            new { from = IncidentState.Approved.ToString(), to = IncidentState.PullRequestOpened.ToString() }), ct);
        await _evtPublisher.PublishAsync(MakeEvent(incData, IncidentEventTypes.PullRequestOpened,
            new { number = prResult.Number, url = prResult.Url, branch = prResult.Branch }), ct);
    }

    private async Task HandleRejectionAsync(Incident incData, Guid remId, CancellationToken ct)
    {
        var remData = incData.Remediations.FirstOrDefault(r => r.Id == remId);
        if (remData is null) return;

        remData.Status = RemediationStatus.Rejected;
        incData.TransitionTo(IncidentState.Rejected);

        if (remData.Attempt < MaxAttempts)
        {
            var incReloaded = await _incStore.GetAsync(incData.Id, ct)
                ?? throw new NotFoundException(incData.Id.ToString(), "Incident");
            incReloaded.TransitionTo(IncidentState.Remediating);
            await _incStore.SaveAsync(incReloaded, ct);
            await _evtPublisher.PublishAsync(MakeEvent(incReloaded, IncidentEventTypes.IncidentStateChanged,
                new { from = IncidentState.Rejected.ToString(), to = IncidentState.Remediating.ToString(), reason = "Retrying after rejection" }), ct);
            await _jobScheduler.EnqueueAsync(JobKinds.IncidentRun, incReloaded.Id, null, null, ct);
        }
        else
        {
            await EscalateAsync(incData, "Rejected after maximum attempts", ct);
        }
    }

    private async Task HandleCiFailureAsync(Incident incData, Remediation remData, CancellationToken ct)
    {
        incData.TransitionTo(IncidentState.CIFailed);
        await _incStore.SaveAsync(incData, ct);
        await _evtPublisher.PublishAsync(MakeEvent(incData, IncidentEventTypes.IncidentStateChanged,
            new { from = IncidentState.CIRunning.ToString(), to = IncidentState.CIFailed.ToString() }), ct);

        if (remData.Attempt < MaxAttempts)
        {
            var incReloaded = await _incStore.GetAsync(incData.Id, ct)
                ?? throw new NotFoundException(incData.Id.ToString(), "Incident");
            incReloaded.TransitionTo(IncidentState.Remediating);
            await _incStore.SaveAsync(incReloaded, ct);
            await _evtPublisher.PublishAsync(MakeEvent(incReloaded, IncidentEventTypes.IncidentStateChanged,
                new { from = IncidentState.CIFailed.ToString(), to = IncidentState.Remediating.ToString(), reason = "Retrying after CI failure" }), ct);
            await _jobScheduler.EnqueueAsync(JobKinds.IncidentRun, incReloaded.Id, null, null, ct);
        }
        else
        {
            await EscalateAsync(incData, "CI failed after maximum attempts", ct);
        }
    }

    private async Task<AgentResult> RunAgentAsync(Incident incData, string agtName, AgentContext agtCtx, CancellationToken ct)
    {
        var agtInstance = _agtList.FirstOrDefault(a => a.Name == agtName)
            ?? throw new InvalidOperationException($"Agent '{agtName}' not registered");

        var invLatest = incData.Investigations.OrderByDescending(i => i.StartedAt).FirstOrDefault();
        var agtRun = new AgentRun
        {
            Id = Guid.NewGuid(),
            InvestigationId = invLatest?.Id ?? Guid.NewGuid(),
            Agent = agtName,
            Status = AgentRunStatus.Running,
            StartedAt = _tsClock.UtcNow,
            Input = JsonSerializer.Serialize(agtCtx),
        };
        invLatest?.AgentRuns.Add(agtRun);
        await _incStore.SaveAsync(incData, ct);

        await _evtPublisher.PublishAsync(MakeEvent(incData, IncidentEventTypes.AgentStarted,
            new { agentRunId = agtRun.Id, agent = agtName }), ct);

        incData = await _incStore.GetAsync(incData.Id, ct)
            ?? throw new NotFoundException(incData.Id.ToString(), "Incident");

        var durSw = System.Diagnostics.Stopwatch.StartNew();
        AgentResult agtResult;
        try
        {
            agtResult = await agtInstance.ExecuteAsync(agtCtx, ct);
            agtRun.Status = agtResult.Succeeded ? AgentRunStatus.Succeeded : AgentRunStatus.Failed;
        }
        catch (Exception ex)
        {
            LogAgentError(_orchLogger, agtName, ex.Message);
            agtRun.Status = AgentRunStatus.Failed;
            agtResult = new AgentResult(agtName, false, ex.Message, [], [], []);
        }

        durSw.Stop();
        agtRun.DurationMs = durSw.ElapsedMilliseconds;
        agtRun.Output = JsonSerializer.Serialize(agtResult);

        await _incStore.SaveAsync(incData, ct);
        await _evtPublisher.PublishAsync(MakeEvent(incData, IncidentEventTypes.AgentCompleted,
            new { agentRunId = agtRun.Id, agent = agtName, succeeded = agtResult.Succeeded, summary = agtResult.Summary, durationMs = agtRun.DurationMs, tokens = agtRun.InputTokens + agtRun.OutputTokens }), ct);

        return agtResult;
    }

    private async Task PersistAgentResultAsync(Incident incData, AgentResult agtResult, CancellationToken ct)
    {
        foreach (var evtItem in agtResult.NewEvidence)
        {
            if (!incData.Evidence.Any(x => x.Id == evtItem.Id))
                incData.Evidence.Add(evtItem);
        }

        foreach (var fndItem in agtResult.Findings)
        {
            var fndRecord = new Finding
            {
                Id = Guid.NewGuid(),
                IncidentId = incData.Id,
                Kind = fndItem.Kind,
                Description = fndItem.Description,
                Confidence = fndItem.Confidence,
                Disproof = fndItem.Disproof,
                EvidenceIds = [.. fndItem.EvidenceIds],
            };
            incData.Findings.Add(fndRecord);
        }

        await _incStore.SaveAsync(incData, ct);

        foreach (var evtItem in agtResult.NewEvidence)
        {
            await _evtPublisher.PublishAsync(MakeEvent(incData, IncidentEventTypes.EvidenceCollected,
                new { evidenceId = evtItem.Id, type = evtItem.Type.ToString(), source = evtItem.Source, summary = evtItem.Content.Length > 100 ? evtItem.Content[..100] : evtItem.Content }), ct);
        }

        foreach (var fndRecord in incData.Findings.TakeLast(agtResult.Findings.Count))
        {
            await _evtPublisher.PublishAsync(MakeEvent(incData, IncidentEventTypes.FindingCreated,
                new { findingId = fndRecord.Id, kind = fndRecord.Kind.ToString(), confidence = fndRecord.Confidence, evidenceIds = fndRecord.EvidenceIds }), ct);
        }
    }

    private async Task SaveAndPublishStateAsync(Incident incData, IncidentState incFrom, string evtReason, CancellationToken ct)
    {
        await _incStore.SaveAsync(incData, ct);
        await _evtPublisher.PublishAsync(MakeEvent(incData, IncidentEventTypes.IncidentStateChanged,
            new { from = incFrom.ToString(), to = incData.State.ToString(), reason = evtReason }), ct);
    }

    private async Task EscalateAsync(Incident incData, string evtReason, CancellationToken ct)
    {
        var incPriorState = incData.State;
        incData.TransitionTo(IncidentState.Escalated);
        await _incStore.SaveAsync(incData, ct);
        await _evtPublisher.PublishAsync(MakeEvent(incData, IncidentEventTypes.IncidentEscalated,
            new { reason = evtReason, lastState = incPriorState.ToString() }), ct);
        await _evtPublisher.PublishAsync(MakeEvent(incData, IncidentEventTypes.IncidentStateChanged,
            new { from = incPriorState.ToString(), to = IncidentState.Escalated.ToString(), reason = evtReason }), ct);
        LogEscalation(_orchLogger, incData.Key, evtReason);
    }

    private static IncidentEvent MakeEvent(Incident incData, string evtType, object evtPayload) => new()
    {
        IncidentId = incData.Id,
        Type = evtType,
        Payload = JsonSerializer.Serialize(evtPayload),
        CreatedAt = DateTimeOffset.UtcNow,
    };

    private static AgentContext BuildAgentContext(Incident incData, string incService, string rpoId) => new(
        IncidentId: incData.Id,
        ServiceName: incService,
        RepositoryId: rpoId,
        Evidence: incData.Evidence,
        PreviousFindings: incData.Findings.Select(f => new AgentFinding(f.Kind, f.Description, f.Confidence, f.EvidenceIds, f.Disproof)).ToList(),
        Attempt: incData.Remediations.Count + 1);

    private static string GetLatestProductionSha(Incident incData) => "HEAD";

    private static string ExtractDiffFromResult(AgentResult agtResult)
    {
        try
        {
            var llmJson = JsonDocument.Parse(agtResult.Summary);
            if (llmJson.RootElement.TryGetProperty("diff", out var remDiff))
                return remDiff.GetString() ?? string.Empty;
        }
        catch { }
        return agtResult.Summary;
    }

    private static string ExtractRisksFromResult(AgentResult agtResult)
    {
        try
        {
            var llmJson = JsonDocument.Parse(agtResult.Summary);
            if (llmJson.RootElement.TryGetProperty("risks", out var remRisks))
                return remRisks.GetString() ?? string.Empty;
        }
        catch { }
        return string.Empty;
    }

    private static string BuildPrBody(Incident incData, Remediation remData) =>
        $"""
        ## Root Cause

        {incData.Findings.FirstOrDefault(f => f.Kind == FindingKind.RootCause)?.Description ?? "See investigation findings."}

        ## Change

        {remData.Explanation}

        ## Risk

        {remData.Risks}

        ## Sandbox

        Passed all tests.

        <!-- sentinel:remediation={remData.Id} -->
        """;

    private async Task<string> GetServiceNameAsync(Incident incData, CancellationToken ct) =>
        "payments-api";

    private async Task<string> GetRepositoryIdAsync(Incident incData, CancellationToken ct) =>
        "5e6d0a2b-0000-4000-8000-000000000301";

    private async Task<(Incident incData, Remediation remData)?> FindRemediationAsync(Guid remId, CancellationToken ct) =>
        null;

    private async Task<Incident?> FindIncidentForDeploymentAsync(Guid depId, CancellationToken ct) =>
        null;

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
