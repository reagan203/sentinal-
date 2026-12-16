using System.Diagnostics;
using System.Text.Json;
using Sentinel.Application.Patches;
using Sentinel.Contracts;
using Sentinel.Domain;
using Sentinel.Domain.Entities;

namespace Sentinel.Application.Orchestration;

public sealed partial class IncidentOrchestrator
{
    private sealed record AgentOutcome(AgentRun Run, AgentResult Result);

    private async Task BeginInvestigatingAsync(Incident incData, CancellationToken ct)
    {
        var evtPending = new List<PendingEvent>();
        Transition(incData, evtPending, IncidentState.Investigating, "Investigation started");
        OpenInvestigation(incData, evtPending);
        await CommitAsync(incData, evtPending, ct);
        await EnqueueRunAsync(incData.Id, null, ct);
    }

    private async Task RunAnalysisStepAsync(Incident incData, string agtName, IncidentState incNext, string evtReason, CancellationToken ct)
    {
        var agtOutcome = await RunAgentAsync(incData, agtName, ct);
        if (agtOutcome is null) return;

        var evtPending = new List<PendingEvent>();
        RecordAgentOutcome(incData, agtOutcome, evtPending);

        if (!agtOutcome.Result.Succeeded)
        {
            TryHalt(incData, evtPending, $"{agtName} failed: {agtOutcome.Result.Summary}");
            await CommitAsync(incData, evtPending, ct);
            return;
        }

        if (incNext == IncidentState.Remediating)
            CloseInvestigation(incData, InvestigationStatus.Completed);

        Transition(incData, evtPending, incNext, evtReason);
        await CommitAsync(incData, evtPending, ct);
        await EnqueueRunAsync(incData.Id, null, ct);
    }

    private async Task RunRemediationAsync(Incident incData, CancellationToken ct)
    {
        var svcCtx = await _svcDirectory.GetAsync(incData.ServiceId, ct);
        var rpoBase = WhyNotFixable(svcCtx) is null ? await ResolveBaseAsync(svcCtx, ct) : _cfgOpts.cfgBaseRef;
        var agtOutcome = await RunAgentAsync(incData, AgentNames.Remediation, ct);
        if (agtOutcome is null) return;

        var evtPending = new List<PendingEvent>();
        RecordAgentOutcome(incData, agtOutcome, evtPending);

        if (!agtOutcome.Result.Succeeded)
        {
            await HaltAsync(incData, evtPending, $"{AgentNames.Remediation} failed: {agtOutcome.Result.Summary}", ct);
            return;
        }

        var remProposal = RemediationProposal.TryParse(agtOutcome.Result.Summary);
        if (remProposal is null)
        {
            await HaltAsync(incData, evtPending, $"{AgentNames.Remediation} returned no usable patch", ct);
            return;
        }

        var remVerdict = PatchPolicy.Evaluate(remProposal.Diff, svcCtx.Project?.AllowedRoots);
        if (!remVerdict.IsAllowed)
        {
            await HaltAsync(incData, evtPending, $"Generated patch violates the patch policy: {string.Join("; ", remVerdict.Reasons)}", ct);
            return;
        }

        foreach (var remOlder in CodePatches(incData).Where(r => r.Status is RemediationStatus.Proposed or RemediationStatus.Validating
                     or RemediationStatus.Validated or RemediationStatus.Approved or RemediationStatus.PullRequestOpened))
            remOlder.Status = RemediationStatus.Superseded;

        var remRecord = new Remediation
        {
            Id = Guid.NewGuid(),
            IncidentId = incData.Id,
            Kind = RemediationKind.CodePatch,
            BranchName = FixBranch(incData),
            BaseSha = rpoBase,
            Diff = remProposal.Diff,
            Explanation = string.IsNullOrWhiteSpace(remProposal.Explanation) ? remProposal.Summary : remProposal.Explanation,
            Risks = remProposal.Risks,
            Attempt = CodePatches(incData).Count() + 1,
            Status = RemediationStatus.Proposed,
            CreatedAt = _tsClock.UtcNow,
        };
        incData.Remediations.Add(remRecord);

        evtPending.Add(new(IncidentEventTypes.RemediationGenerated, new
        {
            remediationId = remRecord.Id,
            filesChanged = remVerdict.Diff.Files,
            linesChanged = remVerdict.Diff.ChangedLines,
        }));
        Transition(incData, evtPending, IncidentState.Validating, $"Fix attempt {remRecord.Attempt} generated; validating in the sandbox");
        await CommitAsync(incData, evtPending, ct);
        await EnqueueRunAsync(incData.Id, null, ct);
    }

    private async Task RunValidationAsync(Incident incData, CancellationToken ct)
    {
        var evtPending = new List<PendingEvent>();
        var remLatest = LatestCodePatch(incData);
        if (remLatest is null)
        {
            await HaltAsync(incData, evtPending, "No remediation found to validate", ct);
            return;
        }

        var svcCtx = await _svcDirectory.GetAsync(incData.ServiceId, ct);
        var remVerdict = PatchPolicy.Evaluate(remLatest.Diff, svcCtx.Project?.AllowedRoots);
        if (!remVerdict.IsAllowed)
        {
            remLatest.Status = RemediationStatus.ValidationFailed;
            await HaltAsync(incData, evtPending, $"Stored patch violates the patch policy: {string.Join("; ", remVerdict.Reasons)}", ct);
            return;
        }

        remLatest.Status = RemediationStatus.Validating;
        await CommitAsync(incData, evtPending, ct);

        var sbxResult = await _sbxRunner.RunAsync(new SandboxRequest(
            RepositoryId: svcCtx.RepositoryId,
            BaseSha: remLatest.BaseSha ?? _cfgOpts.cfgBaseRef,
            UnifiedDiff: remLatest.Diff,
            TestFilter: null,
            Timeout: TimeSpan.FromSeconds(_cfgOpts.cfgSandboxTimeoutSecs),
            Project: svcCtx.Project), ct);

        var vldRun = new ValidationRun
        {
            Id = Guid.NewGuid(),
            RemediationId = remLatest.Id,
            Outcome = sbxResult.Outcome,
            Passed = sbxResult.Passed,
            Failed = sbxResult.Failed,
            Logs = sbxResult.Logs,
            Report = JsonSerializer.Serialize(new { skipped = sbxResult.Skipped, failedTests = sbxResult.FailedTests }),
            DurationMs = sbxResult.DurationMs,
            ExecutedAt = _tsClock.UtcNow,
        };
        remLatest.ValidationRuns.Add(vldRun);
        evtPending.Add(new(IncidentEventTypes.ValidationCompleted, new
        {
            validationRunId = vldRun.Id,
            outcome = sbxResult.Outcome.ToString(),
            passed = sbxResult.Passed,
            failed = sbxResult.Failed,
            durationMs = sbxResult.DurationMs,
        }));

        switch (sbxResult.Outcome)
        {
            case ValidationOutcome.Passed:
                remLatest.Status = RemediationStatus.Validated;
                Transition(incData, evtPending, IncidentState.AwaitingApproval,
                    $"Sandbox passed ({sbxResult.Passed} tests); waiting for approval");
                evtPending.Add(new(IncidentEventTypes.ApprovalRequired, new { remediationId = remLatest.Id }));
                await CommitAsync(incData, evtPending, ct);
                break;

            case ValidationOutcome.Failed:
                remLatest.Status = RemediationStatus.ValidationFailed;
                AddFeedback(incData, evtPending, EvidenceSources.Sandbox, $"sandbox:{vldRun.Id}", new
                {
                    attempt = remLatest.Attempt,
                    outcome = sbxResult.Outcome.ToString(),
                    failed = sbxResult.Failed,
                    failedTests = sbxResult.FailedTests.Take(fbkTestsMax),
                    logsTail = Tail(sbxResult.Logs, fbkLogMax),
                    rejectedDiff = Clip(remLatest.Diff, fbkDiffMax),
                });
                Transition(incData, evtPending, IncidentState.ValidationFailed,
                    $"Sandbox failed ({sbxResult.Failed} failing tests) on attempt {remLatest.Attempt}");
                await RetryOrEscalateAsync(incData, evtPending, ct);
                break;

            default:
                remLatest.Status = RemediationStatus.ValidationFailed;
                await HaltAsync(incData, evtPending, $"Sandbox was {sbxResult.Outcome} on attempt {remLatest.Attempt}; the result cannot be trusted", ct);
                break;
        }
    }

    private async Task RetryOrEscalateAsync(Incident incData, List<PendingEvent> evtPending, CancellationToken ct)
    {
        var remLatest = LatestCodePatch(incData);
        var remAttempts = remLatest?.Attempt ?? 0;

        if (remLatest is not null && remAttempts < _cfgOpts.cfgMaxAttempts)
        {
            Transition(incData, evtPending, IncidentState.Remediating,
                $"{incData.State} on attempt {remAttempts}; retrying (attempt {remAttempts + 1} of {_cfgOpts.cfgMaxAttempts})");
            await CommitAsync(incData, evtPending, ct);
            await EnqueueRunAsync(incData.Id, null, ct);
            return;
        }

        await HaltAsync(incData, evtPending, $"{incData.State} after {remAttempts} of {_cfgOpts.cfgMaxAttempts} attempt(s)", ct);
    }

    /// <summary>
    /// The commit this attempt is written against. Fixed once per attempt, so the sandbox tests and the pull request
    /// starts from the same code; a branch name would move in between, and git apply and the GitHub API need a sha.
    /// </summary>
    private async Task<string> ResolveBaseAsync(ServiceContext svcCtx, CancellationToken ct)
    {
        if (_rpoReader is null || _cfgOpts.cfgBaseRef != OrchestrationOptions.HeadRef) return _cfgOpts.cfgBaseRef;
        var rpoNewest = await _rpoReader.GetRecentCommitsAsync(svcCtx.RepositoryId, 1, ct);
        return rpoNewest.Count > 0 ? rpoNewest[0].Sha : _cfgOpts.cfgBaseRef;
    }

    /// <summary>What a fix needs before work on it starts: code to read, both environments, and a way to test and ship it.</summary>
    private string? WhyNotFixable(ServiceContext svcCtx)
    {
        if (svcCtx.RepositoryId.Length == 0)
            return $"No repository is chosen for {svcCtx.ServiceName}; connect one to its project or pick one for the service";

        var envMissing = new[] { _cfgOpts.cfgStagingEnvironment, _cfgOpts.cfgProductionEnvironment }
            .Where(envName => svcCtx.Environments?.Contains(envName, StringComparer.OrdinalIgnoreCase) == false)
            .ToList();
        if (envMissing.Count > 0)
            return $"{svcCtx.ServiceName} has no {string.Join(" or ", envMissing)} environment, so a fix cannot be shipped";

        var svcMissing = (svcCtx.Delivery ?? new ServiceDelivery()).Missing();
        return svcMissing.Count == 0 ? null : $"{svcCtx.ServiceName} is not set up for fixes yet: set its {string.Join(", ", svcMissing)} on the Services page";
    }

    private async Task<AgentOutcome?> RunAgentAsync(Incident incData, string agtName, CancellationToken ct)
    {
        var evtPending = new List<PendingEvent>();
        var agtRunCount = incData.Investigations.Sum(i => i.AgentRuns.Count);
        if (agtRunCount >= _cfgOpts.cfgMaxAgentRuns)
        {
            await HaltAsync(incData, evtPending, $"Agent run budget exhausted ({agtRunCount} of {_cfgOpts.cfgMaxAgentRuns} runs)", ct);
            return null;
        }

        var tknUsed = TokensUsed(incData);
        if (tknUsed >= _cfgOpts.cfgTokenBudget)
        {
            await HaltAsync(incData, evtPending, $"BudgetExceeded: {tknUsed} of {_cfgOpts.cfgTokenBudget} LLM tokens used", ct);
            return null;
        }

        var agtInstance = _agtList.FirstOrDefault(a => a.Name == agtName)
            ?? throw new InvalidOperationException($"Agent '{agtName}' is not registered");

        var svcCtx = await _svcDirectory.GetAsync(incData.ServiceId, ct);
        if (agtName is AgentNames.CodeAnalysis or AgentNames.Remediation && WhyNotFixable(svcCtx) is { } evtReason)
        {
            await HaltAsync(incData, evtPending, evtReason, ct);
            return null;
        }

        var agtCtx = new AgentContext(
            IncidentId: incData.Id,
            ServiceName: svcCtx.ServiceName,
            RepositoryId: svcCtx.RepositoryId,
            Evidence: incData.Evidence.ToList(),
            PreviousFindings: incData.Findings.Select(f => new AgentFinding(f.Kind, f.Description, f.Confidence, f.EvidenceIds, f.Disproof)).ToList(),
            Attempt: CodePatches(incData).Count() + 1,
            Project: svcCtx.Project);

        var invCurrent = incData.Investigations.OrderByDescending(i => i.StartedAt).FirstOrDefault()
            ?? OpenInvestigation(incData, evtPending);
        var agtRun = new AgentRun
        {
            Id = Guid.NewGuid(),
            InvestigationId = invCurrent.Id,
            Agent = agtName,
            Status = AgentRunStatus.Running,
            StartedAt = _tsClock.UtcNow,
            Input = JsonSerializer.Serialize(new
            {
                agtCtx.IncidentId,
                agtCtx.ServiceName,
                agtCtx.RepositoryId,
                agtCtx.Attempt,
                evidenceIds = agtCtx.Evidence.Select(e => e.Id),
                findings = agtCtx.PreviousFindings.Count,
            }),
        };
        invCurrent.AgentRuns.Add(agtRun);
        evtPending.Add(new(IncidentEventTypes.AgentStarted, new { agentRunId = agtRun.Id, agent = agtName }));
        await CommitAsync(incData, evtPending, ct);

        _llmMeter.Take();
        var durStart = Stopwatch.GetTimestamp();
        AgentResult agtResult;
        try
        {
            agtResult = await agtInstance.ExecuteAsync(agtCtx, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            LogAgentError(_orchLogger, ex, agtName);
            agtResult = new AgentResult(agtName, false, $"{agtName} threw {ex.GetType().Name}: {ex.Message}", [], [], []);
        }

        var llmUsage = _llmMeter.Take();
        agtRun.Status = agtResult.Succeeded ? AgentRunStatus.Succeeded : AgentRunStatus.Failed;
        agtRun.DurationMs = (long)Stopwatch.GetElapsedTime(durStart).TotalMilliseconds;
        agtRun.Model = Clip(llmUsage.Model, FieldLimits.ModelName);
        agtRun.InputTokens = llmUsage.InputTokens;
        agtRun.OutputTokens = llmUsage.OutputTokens;
        agtRun.Output = JsonSerializer.Serialize(new
        {
            agtResult.Succeeded,
            summary = Clip(agtResult.Summary, agtSummaryMax),
            evidenceIds = agtResult.NewEvidence.Select(e => e.Id),
            agtResult.Findings,
            agtResult.NextActions,
            promptFile = llmUsage.PromptFile,
            promptHash = llmUsage.PromptHash,
            llmCalls = llmUsage.Calls,
        });
        return new AgentOutcome(agtRun, agtResult);
    }

    internal static long TokensUsed(Incident incData) =>
        incData.Investigations.SelectMany(i => i.AgentRuns).Sum(r => (long)r.InputTokens + r.OutputTokens);

    private void RecordAgentOutcome(Incident incData, AgentOutcome agtOutcome, List<PendingEvent> evtPending)
    {
        var agtResult = agtOutcome.Result;
        evtPending.Add(new(IncidentEventTypes.AgentCompleted, new
        {
            agentRunId = agtOutcome.Run.Id,
            agent = agtOutcome.Run.Agent,
            succeeded = agtResult.Succeeded,
            summary = Clip(TimelineSummary(agtResult), evtSummaryMax),
            durationMs = agtOutcome.Run.DurationMs,
            tokens = agtOutcome.Run.InputTokens + agtOutcome.Run.OutputTokens,
        }));

        foreach (var evtItem in agtResult.NewEvidence.Where(e => e.IncidentId == incData.Id))
            AddEvidence(incData, evtPending, evtItem);

        if (!agtResult.Succeeded) return;

        var evtKnownIds = incData.Evidence.Select(e => e.Id).ToHashSet();
        foreach (var fndItem in agtResult.Findings.Where(f => !string.IsNullOrWhiteSpace(f.Description)))
        {
            var fndRecord = new Finding
            {
                Id = Guid.NewGuid(),
                IncidentId = incData.Id,
                AgentRunId = agtOutcome.Run.Id,
                Kind = fndItem.Kind,
                Description = fndItem.Description,
                Confidence = Math.Round(Math.Clamp(fndItem.Confidence, 0m, 1m), 2, MidpointRounding.AwayFromZero),
                Disproof = fndItem.Disproof,
                EvidenceIds = fndItem.EvidenceIds.Where(evtKnownIds.Contains).Distinct().ToList(),
            };
            incData.Findings.Add(fndRecord);
            evtPending.Add(new(IncidentEventTypes.FindingCreated, new
            {
                findingId = fndRecord.Id,
                kind = fndRecord.Kind.ToString(),
                confidence = fndRecord.Confidence,
                evidenceIds = fndRecord.EvidenceIds,
                description = Clip(fndRecord.Description, evtSummaryMax),
                disproof = fndRecord.Disproof is null ? null : Clip(fndRecord.Disproof, evtTextMax),
            }));
        }
    }

    private Investigation OpenInvestigation(Incident incData, List<PendingEvent> evtPending)
    {
        var invRecord = new Investigation
        {
            Id = Guid.NewGuid(),
            IncidentId = incData.Id,
            Status = InvestigationStatus.Running,
            StartedAt = _tsClock.UtcNow,
        };
        incData.Investigations.Add(invRecord);
        evtPending.Add(new(IncidentEventTypes.InvestigationStarted, new { investigationId = invRecord.Id }));
        return invRecord;
    }

    private void CloseInvestigation(Incident incData, InvestigationStatus invStatus)
    {
        foreach (var invOpen in incData.Investigations.Where(i => i.Status == InvestigationStatus.Running))
        {
            invOpen.Status = invStatus;
            invOpen.CompletedAt = _tsClock.UtcNow;
        }
    }

    private static string TimelineSummary(AgentResult agtResult) =>
        RemediationProposal.TryParse(agtResult.Summary)?.Summary is { Length: > 0 } remSummary ? remSummary : agtResult.Summary;
}
