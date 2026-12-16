using System.Globalization;
using System.Text.Json;
using Sentinel.Contracts;
using Sentinel.Domain;
using Sentinel.Domain.Entities;

namespace Sentinel.Application.Orchestration;

public sealed partial class IncidentOrchestrator
{
    private async Task ApplyApprovalAsync(Incident incData, Remediation remData, CancellationToken ct)
    {
        switch (incData.State)
        {
            case IncidentState.AwaitingApproval:
                var vldLatest = remData.ValidationRuns.OrderByDescending(v => v.ExecutedAt).FirstOrDefault();
                if (remData.Status != RemediationStatus.Validated || vldLatest?.Outcome != ValidationOutcome.Passed)
                {
                    LogApprovalRefused(_orchLogger, incData.Key, remData.Id, remData.Status.ToString());
                    return;
                }

                var evtPending = new List<PendingEvent>();
                remData.Status = RemediationStatus.Approved;
                Transition(incData, evtPending, IncidentState.Approved, $"Fix attempt {remData.Attempt} approved");
                await CommitAsync(incData, evtPending, ct);
                await OpenPullRequestAsync(incData, ct);
                break;

            case IncidentState.Approved:
                await OpenPullRequestAsync(incData, ct);
                break;

            default:
                LogIgnored(_orchLogger, incData.Key, "approval", incData.State.ToString());
                break;
        }
    }

    private async Task ApplyRejectionAsync(Incident incData, Remediation remData, CancellationToken ct)
    {
        switch (incData.State)
        {
            case IncidentState.AwaitingApproval:
                var evtPending = new List<PendingEvent>();
                remData.Status = RemediationStatus.Rejected;
                var aprLatest = remData.Approvals
                    .Where(a => a.Decision == ApprovalDecision.Rejected)
                    .OrderByDescending(a => a.CreatedAt)
                    .FirstOrDefault();
                AddFeedback(incData, evtPending, EvidenceSources.Review, $"approval:{aprLatest?.Id ?? remData.Id}", new
                {
                    attempt = remData.Attempt,
                    reason = aprLatest?.Reason ?? "(no reason given)",
                    rejectedDiff = Clip(remData.Diff, fbkDiffMax),
                });
                Transition(incData, evtPending, IncidentState.Rejected, $"Fix attempt {remData.Attempt} rejected by a reviewer");
                await RetryOrEscalateAsync(incData, evtPending, ct);
                break;

            case IncidentState.Rejected:
                await RetryOrEscalateAsync(incData, [], ct);
                break;

            default:
                LogIgnored(_orchLogger, incData.Key, "rejection", incData.State.ToString());
                break;
        }
    }

    private async Task OpenPullRequestAsync(Incident incData, CancellationToken ct)
    {
        var remData = LatestCodePatch(incData);
        if (remData is null || remData.Status != RemediationStatus.Approved)
        {
            LogNoApprovedRemediation(_orchLogger, incData.Key);
            return;
        }

        var svcCtx = await _svcDirectory.GetAsync(incData.ServiceId, ct);
        var prInfo = await _prGateway.OpenPullRequestAsync(new OpenPrRequest(
            RepositoryId: svcCtx.RepositoryId,
            IncidentKey: incData.Key,
            BranchName: FixBranch(incData),
            Title: Clip($"{incData.Key}: {incData.Title}", prTitleMax),
            Body: BuildPrBody(incData, remData),
            Labels: ["sentinel", $"incident:{incData.Key}"],
            UnifiedDiff: remData.Diff,
            BaseSha: remData.BaseSha ?? _cfgOpts.cfgBaseRef,
            Project: svcCtx.Project), ct);

        var evtPending = new List<PendingEvent>();
        remData.BranchName = prInfo.Branch;
        remData.Status = RemediationStatus.PullRequestOpened;
        Transition(incData, evtPending, IncidentState.PullRequestOpened, $"Pull request #{prInfo.Number} opened");
        evtPending.Add(new(IncidentEventTypes.PullRequestOpened, new { number = prInfo.Number, url = prInfo.Url, branch = prInfo.Branch }));
        await CommitAsync(incData, evtPending, ct);
    }

    private async Task ApplyCiRunAsync(Incident incData, PipelineEvent evtPipeline, CancellationToken ct)
    {
        if (incData.State is not (IncidentState.PullRequestOpened or IncidentState.CIRunning))
        {
            LogIgnored(_orchLogger, incData.Key, evtPipeline.Workflow, incData.State.ToString());
            return;
        }

        var evtPending = new List<PendingEvent>();
        var ciStarted = (IncidentState.CIRunning, "CI started on the fix branch");

        if (evtPipeline.Status != PipelineRunStatus.Completed)
        {
            if (incData.State == IncidentState.PullRequestOpened)
            {
                AdvanceAlong(incData, evtPending, ciStarted);
                await CommitAsync(incData, evtPending, ct);
            }
            return;
        }

        if (evtPipeline.Job is not null) return;

        switch (evtPipeline.Conclusion)
        {
            case PipelineConclusion.Success:
                AdvanceAlong(incData, evtPending, ciStarted,
                    (IncidentState.DeployingStaging, "CI passed; waiting for the staging deployment"));
                await CommitAsync(incData, evtPending, ct);
                break;

            case PipelineConclusion.Failure or PipelineConclusion.TimedOut or PipelineConclusion.ActionRequired:
                var remLatest = LatestCodePatch(incData);
                AddFeedback(incData, evtPending, EvidenceSources.Ci, $"ci:{evtPipeline.RunId}", new
                {
                    attempt = remLatest?.Attempt,
                    workflow = evtPipeline.Workflow,
                    conclusion = evtPipeline.Conclusion.ToString(),
                    url = evtPipeline.Url,
                    rejectedDiff = remLatest is null ? null : Clip(remLatest.Diff, fbkDiffMax),
                });
                AdvanceAlong(incData, evtPending, ciStarted,
                    (IncidentState.CIFailed, $"CI {evtPipeline.Conclusion} on attempt {remLatest?.Attempt}"));
                await RetryOrEscalateAsync(incData, evtPending, ct);
                break;

            default:
                LogIgnored(_orchLogger, incData.Key, $"{evtPipeline.Workflow}:{evtPipeline.Conclusion?.ToString() ?? "none"}", incData.State.ToString());
                break;
        }
    }

    private async Task ApplyCdRunAsync(Incident incData, PipelineEvent evtPipeline, CancellationToken ct)
    {
        var cdIsProductionJob = string.Equals(evtPipeline.Job, _cfgOpts.cfgProductionJob, StringComparison.OrdinalIgnoreCase);
        var cdProductionStarted = evtPipeline.Status == PipelineRunStatus.InProgress
            || (evtPipeline.Status == PipelineRunStatus.Completed && evtPipeline.Conclusion == PipelineConclusion.Success);

        if (cdIsProductionJob && cdProductionStarted && incData.State == IncidentState.AwaitingProductionApproval)
        {
            var evtPending = new List<PendingEvent>();
            AdvanceAlong(incData, evtPending, (IncidentState.DeployingProduction, "Production deployment approved and running"));
            await CommitAsync(incData, evtPending, ct);
            return;
        }

        if (evtPipeline.Job is not null) return;

        if (evtPipeline.Status != PipelineRunStatus.Completed)
        {
            await ResumeDeliveryAsync(incData, evtPipeline, ct);
            return;
        }

        if (evtPipeline.Conclusion == PipelineConclusion.Success) return;

        switch (incData.State)
        {
            case IncidentState.DeployingStaging or IncidentState.AwaitingProductionApproval or IncidentState.DeployingProduction:
                await FailDeliveryAsync(incData, evtPipeline, incData.State, ct);
                break;

            // Staging is deployed and still being measured. The verdict comes first; it decides where the failure leads.
            case IncidentState.VerifyingStaging:
                var evtPending = new List<PendingEvent>();
                incData.FailedDeliveryState = IncidentState.AwaitingProductionApproval;
                RecordDeliveryFailure(incData, evtPending, evtPipeline, IncidentState.AwaitingProductionApproval);
                await CommitAsync(incData, evtPending, ct);
                break;

            default:
                LogIgnored(_orchLogger, incData.Key, $"{evtPipeline.Workflow}:{evtPipeline.Conclusion}", incData.State.ToString());
                break;
        }
    }

    /// <summary>
    /// A fix pull request closed without merging ships nothing, so the incident goes to a human. Reopening and merging it
    /// later carries on from the staging deployment.
    /// </summary>
    private async Task ApplyPullRequestAsync(Incident incData, PipelineEvent evtPipeline, CancellationToken ct)
    {
        if (evtPipeline.Conclusion == PipelineConclusion.Failure && incData.State == IncidentState.Approved)
        {
            await HaltAsync(incData, [], "The fix was approved, but GitHub did not accept its pull request. Check the GitHub App and the service's repository, then close the incident; a new one opens if the problem is still there.", ct);
            return;
        }

        if (evtPipeline.Conclusion != PipelineConclusion.Cancelled
            || incData.State is not (IncidentState.PullRequestOpened or IncidentState.CIRunning or IncidentState.DeployingStaging))
            return;

        incData.FailedDeliveryState = IncidentState.DeployingStaging;
        await HaltAsync(incData, [], $"The fix pull request was closed without merging ({evtPipeline.Url}). Reopen and merge it to carry on, or close the incident.", ct);
    }

    /// <summary>The run that was to deploy or roll back failed: a human takes over, and the incident can be closed.</summary>
    private async Task FailDeliveryAsync(Incident incData, PipelineEvent evtPipeline, IncidentState incFailed, CancellationToken ct)
    {
        var evtPending = new List<PendingEvent>();
        LogDeliveryFailed(_orchLogger, incData.Key, evtPipeline.Workflow, evtPipeline.Conclusion?.ToString() ?? "none", incFailed.ToString());
        RecordDeliveryFailure(incData, evtPending, evtPipeline, incFailed);
        incData.FailedDeliveryState = incFailed;
        await HaltAsync(incData, evtPending, DeliveryFailureReason(incFailed, evtPipeline), ct);
    }

    private void RecordDeliveryFailure(Incident incData, List<PendingEvent> evtPending, PipelineEvent evtPipeline, IncidentState incFailed) =>
        AddFeedback(incData, evtPending, EvidenceSources.Delivery, $"delivery:{evtPipeline.RunId}:{evtPipeline.Attempt}", new
        {
            workflow = evtPipeline.Workflow,
            conclusion = evtPipeline.Conclusion?.ToString(),
            runId = evtPipeline.RunId,
            attempt = evtPipeline.Attempt,
            url = evtPipeline.Url,
            state = incFailed.ToString(),
        });

    private static string DeliveryFailureReason(IncidentState incFailed, PipelineEvent evtPipeline)
    {
        var depWhat = incFailed switch
        {
            IncidentState.DeployingStaging => "The staging deployment",
            IncidentState.AwaitingProductionApproval => "The production deployment",
            IncidentState.RollingBack => "The rollback",
            _ => "The production deployment",
        };
        var depHow = evtPipeline.Conclusion switch
        {
            PipelineConclusion.Cancelled => "was cancelled",
            PipelineConclusion.TimedOut => "timed out",
            PipelineConclusion.Skipped => "was skipped",
            _ when incFailed == IncidentState.AwaitingProductionApproval => "was turned down or failed before it started",
            _ => "failed",
        };
        return $"{depWhat} {depHow} in GitHub ({evtPipeline.Workflow}, {evtPipeline.Url}). Re-run it to carry on, or close the incident.";
    }

    /// <summary>Someone re-ran the failed run: the incident carries on from the step that failed.</summary>
    private async Task ResumeDeliveryAsync(Incident incData, PipelineEvent evtPipeline, CancellationToken ct)
    {
        if (incData.FailedDeliveryState is not { } incFailed || evtPipeline.Attempt < 2) return;

        var evtPending = new List<PendingEvent>();
        if (incData.State == IncidentState.Escalated)
            Resume(incData, evtPending, incFailed, $"{evtPipeline.Workflow} was re-run in GitHub (attempt {evtPipeline.Attempt})");
        else
            incData.FailedDeliveryState = null;
        await CommitAsync(incData, evtPending, ct);
    }

    private void Resume(Incident incData, List<PendingEvent> evtPending, IncidentState incTo, string evtReason)
    {
        incData.FailedDeliveryState = null;
        Transition(incData, evtPending, incTo, evtReason);
    }

    /// <summary>
    /// A deployment arrived for an incident whose delivery had failed: the re-run worked, even if GitHub's "re-run"
    /// message never reached us. Any other escalated incident stays with its human.
    /// </summary>
    private void ResumeForDeployment(Incident incData, List<PendingEvent> evtPending, DeploymentFacts depFacts)
    {
        if (incData.State != IncidentState.Escalated || incData.FailedDeliveryState is not { } incFailed) return;

        IncidentState? incTo = (depFacts.Type == DeploymentType.Rollback, incFailed == IncidentState.RollingBack) switch
        {
            (true, true) => IncidentState.RollingBack,
            (false, false) when IsEnvironment(depFacts, _cfgOpts.cfgStagingEnvironment) => IncidentState.DeployingStaging,
            (false, false) when IsEnvironment(depFacts, _cfgOpts.cfgProductionEnvironment) => IncidentState.DeployingProduction,
            _ => null,
        };
        if (incTo is { } incNext)
            Resume(incData, evtPending, incNext, $"{depFacts.Environment} deployment {depFacts.Version} arrived after the failed run");
    }

    private async Task ApplyDeploymentAsync(Incident incData, DeploymentFacts depFacts, CancellationToken ct)
    {
        var evtPending = new List<PendingEvent>();
        ResumeForDeployment(incData, evtPending, depFacts);

        if (depFacts.Type == DeploymentType.Rollback)
        {
            if (!IsEnvironment(depFacts, _cfgOpts.cfgProductionEnvironment)) return;
            if (incData.State == IncidentState.VerifyingRecovery)
                Transition(incData, evtPending, IncidentState.RollingBack, "Rollback approved; rolling production back");
            if (incData.State != IncidentState.RollingBack) return;
            FinishRollback(incData, evtPending, $"Rolled back {depFacts.Environment} to {depFacts.Version}");
            await CommitAsync(incData, evtPending, ct);
            return;
        }

        if (IsEnvironment(depFacts, _cfgOpts.cfgStagingEnvironment)
            && incData.State is IncidentState.PullRequestOpened or IncidentState.CIRunning or IncidentState.DeployingStaging or IncidentState.VerifyingStaging)
        {
            AdvanceAlong(incData, evtPending,
                (IncidentState.CIRunning, "CI started on the fix branch"),
                (IncidentState.DeployingStaging, "CI passed; deploying to staging"),
                (IncidentState.VerifyingStaging, $"Staging deployment {depFacts.Version} recorded; verifying"));
        }
        else if (IsEnvironment(depFacts, _cfgOpts.cfgProductionEnvironment)
            && incData.State is IncidentState.VerifyingStaging or IncidentState.AwaitingProductionApproval or IncidentState.DeployingProduction or IncidentState.VerifyingRecovery)
        {
            AdvanceAlong(incData, evtPending,
                (IncidentState.AwaitingProductionApproval, "Staging verified by the deployment gate"),
                (IncidentState.DeployingProduction, "Production deployment approved"),
                (IncidentState.VerifyingRecovery, $"Production deployment {depFacts.Version} recorded; verifying recovery"));
        }
        else
        {
            LogIgnored(_orchLogger, incData.Key, $"deployment:{depFacts.Environment}", incData.State.ToString());
            return;
        }

        await CommitAsync(incData, evtPending, ct);
        await EnqueueRunAsync(incData.Id, _tsClock.UtcNow.AddSeconds(_cfgOpts.cfgVerifyPollSecs), ct);
    }

    private async Task VerifyStagingAsync(Incident incData, CancellationToken ct)
    {
        var evtPending = new List<PendingEvent>();
        var depFacts = await _depCatalog.FindLatestForIncidentAsync(incData.Id, _cfgOpts.cfgStagingEnvironment, ct);
        if (depFacts is null)
        {
            Transition(incData, evtPending, IncidentState.StagingRegression, "No staging deployment found to verify");
            await HaltAsync(incData, evtPending, "No staging deployment found to verify", ct);
            return;
        }

        var depVerdict = await DecideAsync(incData.Id, depFacts, ct);
        if (depVerdict is null) return;

        RecordVerdict(incData, evtPending, depFacts, depVerdict);
        if (depVerdict.Result == VerificationResultKind.Passed)
        {
            Transition(incData, evtPending, IncidentState.AwaitingProductionApproval,
                $"Staging verified ({depVerdict.Reason}); waiting for production approval");
            if (incData.FailedDeliveryState is not null)
                TryHalt(incData, evtPending, "Staging is verified, but the deployment run failed in GitHub before production. Re-run it to carry on, or close the incident.");
            await CommitAsync(incData, evtPending, ct);
            return;
        }

        incData.FailedDeliveryState = null;
        var depReason = $"Staging verification {depVerdict.Result}: {depVerdict.Reason}";
        Transition(incData, evtPending, IncidentState.StagingRegression, depReason);
        await HaltAsync(incData, evtPending, depReason, ct);
    }

    private async Task VerifyRecoveryAsync(Incident incData, CancellationToken ct)
    {
        var evtPending = new List<PendingEvent>();
        var depFacts = await _depCatalog.FindLatestForIncidentAsync(incData.Id, _cfgOpts.cfgProductionEnvironment, ct);
        if (depFacts is null)
        {
            LogNoDeployment(_orchLogger, incData.Key, _cfgOpts.cfgProductionEnvironment);
            return;
        }

        if (incData.Evidence.Any(e => e.ToolCallId == VerdictToolCallId(depFacts)))
        {
            LogNothingToDo(_orchLogger, incData.Key, incData.State.ToString());
            return;
        }

        var depVerdict = await DecideAsync(incData.Id, depFacts, ct);
        if (depVerdict is null) return;

        RecordVerdict(incData, evtPending, depFacts, depVerdict);
        if (depVerdict.Result == VerificationResultKind.Passed)
        {
            var tsResolved = _tsClock.UtcNow;
            incData.ResolvedAt = tsResolved;
            Transition(incData, evtPending, IncidentState.Resolved, $"Recovery verified in production: {depVerdict.Reason}");
            evtPending.Add(new(IncidentEventTypes.IncidentResolved, new
            {
                resolvedAt = tsResolved,
                durationSeconds = (long)Math.Max(0, (tsResolved - incData.StartedAt).TotalSeconds),
            }));
        }
        else
        {
            LogRecoveryNotConfirmed(_orchLogger, incData.Key, depVerdict.Result.ToString(), depVerdict.Reason);
        }

        await CommitAsync(incData, evtPending, ct);
        if (depVerdict.Result != VerificationResultKind.Passed && _rbProposer is not null)
            await _rbProposer.ProposeAsync(incData.ServiceId, depFacts.Environment, $"Production recovery not confirmed for {incData.Key}: {depVerdict.Reason}", ct);
    }

    private async Task<VerificationResult?> DecideAsync(Guid incId, DeploymentFacts depFacts, CancellationToken ct)
    {
        var depVerdict = await _depVerifier.VerifyAsync(depFacts.Id, ct);
        var depDeadlinePassed = _tsClock.UtcNow >= depFacts.DeployedAt.AddSeconds(_cfgOpts.cfgVerifyDeadlineSecs);

        if (depVerdict.Result == VerificationResultKind.Pending
            || (depVerdict.Result == VerificationResultKind.Inconclusive && !depDeadlinePassed))
        {
            await EnqueueRunAsync(incId, _tsClock.UtcNow.AddSeconds(_cfgOpts.cfgVerifyPollSecs), ct);
            return null;
        }

        return depVerdict;
    }

    private void RecordVerdict(Incident incData, List<PendingEvent> evtPending, DeploymentFacts depFacts, VerificationResult depVerdict)
    {
        AddEvidence(incData, evtPending, new EvidenceItem(
            Guid.NewGuid(), incData.Id, EvidenceType.Deployment, "verifier", VerdictToolCallId(depFacts),
            JsonSerializer.Serialize(new
            {
                deploymentId = depFacts.Id,
                environment = depFacts.Environment,
                version = depFacts.Version,
                result = depVerdict.Result.ToString(),
                reason = depVerdict.Reason,
                baseline = depVerdict.Baseline,
                post = depVerdict.Post,
            }),
            _tsClock.UtcNow));
        evtPending.Add(new(IncidentEventTypes.DeploymentVerified, new
        {
            deploymentId = depFacts.Id,
            result = depVerdict.Result.ToString(),
            baseline = depVerdict.Baseline,
            post = depVerdict.Post,
        }));
    }

    private async Task ApplyRollbackDecisionAsync(Incident incData, ApprovalDecision decision, CancellationToken ct)
    {
        if (decision != ApprovalDecision.Approved || incData.State != IncidentState.VerifyingRecovery)
        {
            LogIgnored(_orchLogger, incData.Key, $"rollback:{decision}", incData.State.ToString());
            return;
        }

        var evtPending = new List<PendingEvent>();
        Transition(incData, evtPending, IncidentState.RollingBack, "Rollback approved; rolling production back");
        await CommitAsync(incData, evtPending, ct);
    }

    private async Task ApplyRollbackRunAsync(Incident incData, PipelineEvent evtPipeline, CancellationToken ct)
    {
        if (evtPipeline.Job is not null) return;
        if (evtPipeline.Status != PipelineRunStatus.Completed)
        {
            if (incData.FailedDeliveryState == IncidentState.RollingBack) await ResumeDeliveryAsync(incData, evtPipeline, ct);
            return;
        }

        if (incData.State != IncidentState.RollingBack) return;
        if (evtPipeline.Conclusion != PipelineConclusion.Success)
        {
            await FailDeliveryAsync(incData, evtPipeline, IncidentState.RollingBack, ct);
            return;
        }

        var evtPending = new List<PendingEvent>();
        FinishRollback(incData, evtPending, "Rollback workflow completed");
        await CommitAsync(incData, evtPending, ct);
    }

    private void FinishRollback(Incident incData, List<PendingEvent> evtPending, string evtReason)
    {
        Transition(incData, evtPending, IncidentState.RolledBack, evtReason);
        TryHalt(incData, evtPending, "Production was rolled back; the fix needs a human");
    }

    private static bool IsEnvironment(DeploymentFacts depFacts, string cfgEnvironment) =>
        string.Equals(depFacts.Environment, cfgEnvironment, StringComparison.OrdinalIgnoreCase);

    private static string VerdictToolCallId(DeploymentFacts depFacts) => $"verify:{depFacts.Id}";

    private static string BuildPrBody(Incident incData, Remediation remData)
    {
        var fndRoot = Clip(incData.Findings.LastOrDefault(f => f.Kind == FindingKind.RootCause)?.Description ?? "See the investigation findings.", prTextMax);
        var fndLocation = incData.Findings.LastOrDefault(f => f.Kind == FindingKind.CodeLocation)?.Description is { } fndLoc ? Clip(fndLoc.Replace("`", "'", StringComparison.Ordinal), 300) : null;
        var vldLatest = remData.ValidationRuns.OrderByDescending(v => v.ExecutedAt).FirstOrDefault();
        var vldSummary = vldLatest is null
            ? "No sandbox run recorded."
            : string.Create(CultureInfo.InvariantCulture,
                $"{vldLatest.Outcome}: {vldLatest.Passed} passed, {vldLatest.Failed} failed in {vldLatest.DurationMs} ms.");

        return $"""
            ## Root cause

            {fndRoot}
            {(fndLocation is null ? string.Empty : $"\nLocation: `{fndLocation}`\n")}
            ## Change

            {Clip(remData.Explanation, prTextMax)}

            ## Risk

            {(string.IsNullOrWhiteSpace(remData.Risks) ? "None identified." : Clip(remData.Risks, prTextMax))}

            ## Sandbox

            {vldSummary}

            Attempt {remData.Attempt} for {incData.Key}.

            <!-- sentinel:remediation={remData.Id} -->
            """;
    }
}
