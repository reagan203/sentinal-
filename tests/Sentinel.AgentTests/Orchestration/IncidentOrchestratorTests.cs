using System.Text.Json;
using Sentinel.AgentTests.Fakes;
using Sentinel.Application.Orchestration;
using Sentinel.Contracts;
using Sentinel.Domain;
using Sentinel.Domain.Entities;
using static Sentinel.AgentTests.Fakes.OrchestrationHarness;

namespace Sentinel.AgentTests.Orchestration;

[Trait("Category", "Agent")]
public sealed class IncidentOrchestratorTests
{
    private static JsonElement Payload(IncidentEvent evt) => JsonDocument.Parse(evt.Payload).RootElement;

    [Fact]
    [Trait("Id", "AI-T70")]
    public async Task StartInvestigation_MissingIncident_Throws()
    {
        var h = new OrchestrationHarness();
        await Should.ThrowAsync<NotFoundException>(() => h.RunAsync(Guid.NewGuid()));
    }

    [Fact]
    [Trait("Id", "AI-T71")]
    public async Task Detected_MovesToInvestigating_PublishesAndSchedules()
    {
        var h = new OrchestrationHarness();
        var id = await h.NewIncidentAsync();
        await h.RunAsync(id);

        h.State(id).ShouldBe(IncidentState.Investigating);
        h.Events.OfType(IncidentEventTypes.IncidentStateChanged).ShouldHaveSingleItem();
        h.Events.OfType(IncidentEventTypes.InvestigationStarted).ShouldHaveSingleItem();
        h.Jobs.Scheduled.ShouldContain(j => j.Kind == JobKinds.IncidentRun && j.IncidentId == id);
    }

    [Theory]
    [Trait("Id", "PL-24")]
    [InlineData(IncidentState.AnalyzingCode)]
    [InlineData(IncidentState.Remediating)]
    public async Task CodeStep_ServiceWithoutRepository_EscalatesWithoutCallingTheAgent(IncidentState state)
    {
        var h = new OrchestrationHarness(new OrchestrationOptions { cfgServiceName = "orders-api", cfgRepositoryId = "" });
        var id = await h.NewIncidentAsync(state);
        await h.RunAsync(id);

        h.State(id).ShouldBe(IncidentState.Escalated);
        h.Get(id).Investigations.SelectMany(i => i.AgentRuns).ShouldBeEmpty();
        Payload(h.Events.OfType(IncidentEventTypes.IncidentEscalated).ShouldHaveSingleItem()).GetProperty("reason").GetString()!.ShouldContain("orders-api");
    }

    [Theory]
    [Trait("Id", "PL-24")]
    [InlineData("staging", "production")]
    [InlineData("production", "staging")]
    public async Task CodeStep_ServiceWithoutBothEnvironments_EscalatesBeforeAnyFix(string has, string missing)
    {
        var h = new OrchestrationHarness(services: new OneService(new ServiceContext("orders-api", Guid.NewGuid().ToString(), [has])));
        var id = await h.NewIncidentAsync(IncidentState.AnalyzingCode);
        await h.RunAsync(id);

        h.State(id).ShouldBe(IncidentState.Escalated);
        h.Get(id).Investigations.SelectMany(i => i.AgentRuns).ShouldBeEmpty();
        Payload(h.Events.OfType(IncidentEventTypes.IncidentEscalated).ShouldHaveSingleItem()).GetProperty("reason").GetString()!.ShouldContain($"orders-api has no {missing} environment");
    }

    private sealed class OneService(ServiceContext service) : IServiceDirectory
    {
        public Task<ServiceContext> GetAsync(Guid serviceId, CancellationToken ct) => Task.FromResult(service);
    }

    [Fact]
    [Trait("Id", "AI-T72")]
    public async Task HappyPath_ReachesAwaitingApproval_WithValidatedPatch()
    {
        var h = new OrchestrationHarness();
        var id = await h.AwaitingApprovalAsync();

        var inc = h.Get(id);
        var rem = inc.Remediations.ShouldHaveSingleItem();
        rem.Status.ShouldBe(RemediationStatus.Validated);
        rem.Attempt.ShouldBe(1);
        rem.ValidationRuns.ShouldHaveSingleItem().Outcome.ShouldBe(ValidationOutcome.Passed);
        h.Events.OfType(IncidentEventTypes.ApprovalRequired).ShouldHaveSingleItem();
        h.Events.OfType(IncidentEventTypes.RemediationGenerated).ShouldHaveSingleItem();
        h.Sandbox.Requests.ShouldHaveSingleItem().RepositoryId.ShouldBe(h.Options.cfgRepositoryId);
    }

    [Fact]
    [Trait("Id", "AI-T73")]
    public async Task HappyPath_EndToEnd_ReachesResolved()
    {
        var h = new OrchestrationHarness();
        var id = await h.ResolvedAsync();

        var inc = h.Get(id);
        inc.State.ShouldBe(IncidentState.Resolved);
        inc.ResolvedAt.ShouldNotBeNull();
        h.Gateway.Opened.ShouldHaveSingleItem().BranchName.ShouldBe($"sentinel/fix-{inc.Key}");
        h.Events.OfType(IncidentEventTypes.PullRequestOpened).ShouldHaveSingleItem();
        h.Events.OfType(IncidentEventTypes.IncidentResolved).ShouldHaveSingleItem();
        h.Events.OfType(IncidentEventTypes.DeploymentVerified).Count().ShouldBe(2);
    }

    [Fact]
    [Trait("Id", "AI-T74")]
    public async Task HappyPath_EventSequencesAreGapFree_AndUseClock()
    {
        var h = new OrchestrationHarness();
        var id = await h.ResolvedAsync();

        var evts = h.Events.Events.Where(e => e.IncidentId == id).ToList();
        evts.Select(e => e.Sequence).ToList().ShouldBe(Enumerable.Range(1, evts.Count).ToList());
        evts.ShouldAllBe(e => e.CreatedAt == h.Clock.UtcNow);
    }

    [Fact]
    [Trait("Id", "AI-T75")]
    public async Task HappyPath_StateChangedEventsFormAValidChain()
    {
        var h = new OrchestrationHarness();
        var id = await h.ResolvedAsync();

        var changes = h.Events.OfType(IncidentEventTypes.IncidentStateChanged).Where(e => e.IncidentId == id).Select(Payload).ToList();
        changes[0].GetProperty("from").GetString().ShouldBe("Detected");
        for (var i = 1; i < changes.Count; i++)
            changes[i].GetProperty("from").GetString().ShouldBe(changes[i - 1].GetProperty("to").GetString());
        foreach (var c in changes)
            IncidentTransitions.IsAllowed(Enum.Parse<IncidentState>(c.GetProperty("from").GetString()!), Enum.Parse<IncidentState>(c.GetProperty("to").GetString()!)).ShouldBeTrue();
        changes[^1].GetProperty("to").GetString().ShouldBe("Resolved");
    }

    [Fact]
    [Trait("Id", "AI-T76")]
    public async Task InvestigationFails_Escalates_WithLastState()
    {
        var h = new OrchestrationHarness();
        h.Investigation.Default = _ => Failed(AgentNames.Investigation);
        var id = await h.NewIncidentAsync();
        await h.RunUntilAsync(id, IncidentState.Escalated);

        var esc = Payload(h.Events.OfType(IncidentEventTypes.IncidentEscalated).ShouldHaveSingleItem());
        esc.GetProperty("lastState").GetString().ShouldBe("Investigating");
        h.Get(id).Investigations.ShouldAllBe(i => i.Status == InvestigationStatus.Failed);
    }

    [Fact]
    [Trait("Id", "AI-T77")]
    public async Task DiagnosisFails_GoesToNeedsHumanInvestigation()
    {
        var h = new OrchestrationHarness();
        h.Diagnosis.Default = _ => Failed(AgentNames.Diagnosis);
        var id = await h.NewIncidentAsync();
        await h.RunUntilAsync(id, IncidentState.NeedsHumanInvestigation);
        h.Events.OfType(IncidentEventTypes.IncidentEscalated).ShouldBeEmpty();
    }

    [Fact]
    [Trait("Id", "AI-T78")]
    public async Task AgentThrows_IsRecordedAsFailure_AndEscalates()
    {
        var h = new OrchestrationHarness();
        h.CodeAnalysis.Default = _ => throw new InvalidOperationException("boom");
        var id = await h.NewIncidentAsync();
        await h.RunUntilAsync(id, IncidentState.Escalated);

        var run = h.Get(id).Investigations.SelectMany(i => i.AgentRuns).ToList().Single(r => r.Agent == AgentNames.CodeAnalysis);
        run.Status.ShouldBe(AgentRunStatus.Failed);
    }

    [Fact]
    [Trait("Id", "AI-T79")]
    public async Task MissingAgent_FailsLoudly_WithoutChangingState()
    {
        var h = new OrchestrationHarness();
        h.Build([h.Investigation]);
        var id = await h.NewIncidentAsync();
        await h.RunAsync(id);
        await h.RunAsync(id);
        await Should.ThrowAsync<InvalidOperationException>(() => h.RunAsync(id));
        h.State(id).ShouldBe(IncidentState.Diagnosing);
    }

    [Fact]
    [Trait("Id", "AI-T80")]
    public async Task AgentRuns_PublishStartedAndCompleted_ForEveryRun()
    {
        var h = new OrchestrationHarness();
        var id = await h.AwaitingApprovalAsync();

        var runs = h.Get(id).Investigations.SelectMany(i => i.AgentRuns).ToList();
        runs.Count.ShouldBe(4);
        h.Events.OfType(IncidentEventTypes.AgentStarted).Count().ShouldBe(4);
        var completed = h.Events.OfType(IncidentEventTypes.AgentCompleted).Select(Payload).ToList();
        completed.Count.ShouldBe(4);
        completed.ShouldAllBe(p => p.GetProperty("succeeded").GetBoolean());
    }

    [Fact]
    [Trait("Id", "AI-T81")]
    public async Task Findings_AreLinkedToRun_ClampedAndFilteredToKnownEvidence()
    {
        var h = new OrchestrationHarness();
        h.Diagnosis.Default = ctx => Ok(AgentNames.Diagnosis, "leak",
            new AgentFinding(FindingKind.Hypothesis, "leak", 7.5m, [Guid.NewGuid(), .. ctx.Evidence.Select(e => e.Id)], null));
        var id = await h.NewIncidentAsync();
        await h.RunUntilAsync(id, IncidentState.AnalyzingCode);

        var inc = h.Get(id);
        var finding = inc.Findings.Single(f => f.Kind == FindingKind.Hypothesis);
        finding.Confidence.ShouldBe(1m);
        finding.AgentRunId.ShouldBe(inc.Investigations.SelectMany(i => i.AgentRuns).ToList().Single(r => r.Agent == AgentNames.Diagnosis).Id);
        finding.EvidenceIds.ShouldAllBe(e => inc.Evidence.Any(x => x.Id == e));
    }

    [Fact]
    [Trait("Id", "AI-T82")]
    public async Task Evidence_ForAnotherIncident_IsDropped()
    {
        var h = new OrchestrationHarness();
        h.Investigation.Default = ctx => Evidence(ctx with { IncidentId = Guid.NewGuid() });
        var id = await h.NewIncidentAsync();
        await h.RunUntilAsync(id, IncidentState.Diagnosing);
        h.Get(id).Evidence.ShouldBeEmpty();
    }

    [Fact]
    [Trait("Id", "CT-12")]
    public async Task RepeatedRuns_AfterTerminalStep_DoNotRepeatWork()
    {
        var h = new OrchestrationHarness();
        var id = await h.AwaitingApprovalAsync();
        var before = h.Events.Events.Count;

        await h.RunAsync(id);
        await h.RunAsync(id);

        h.Events.Events.Count.ShouldBe(before);
        h.Remediation.Calls.Count.ShouldBe(1);
        h.Sandbox.Requests.Count.ShouldBe(1);
    }

    [Fact]
    [Trait("Id", "AI-T83")]
    public async Task InvalidPatch_FromAgent_EscalatesWithoutReachingSandbox()
    {
        var h = new OrchestrationHarness();
        h.Remediation.Default = _ => Proposal("--- a/demo/PaymentsApi/Payments.csproj\n+++ b/demo/PaymentsApi/Payments.csproj\n@@ -1,1 +1,1 @@\n-a\n+b\n");
        var id = await h.NewIncidentAsync();
        await h.RunUntilAsync(id, IncidentState.Escalated, 60);

        h.Sandbox.Requests.ShouldBeEmpty();
        h.Get(id).Remediations.ShouldNotContain(r => r.Diff.Contains(".csproj"));
    }

    [Fact]
    [Trait("Id", "AI-T84")]
    public async Task SandboxFailure_RecordsFeedback_AndRetries()
    {
        var h = new OrchestrationHarness();
        h.Sandbox.Then(ValidationOutcome.Failed);
        var id = await h.NewIncidentAsync();
        await h.RunUntilAsync(id, IncidentState.AwaitingApproval, 40);

        var inc = h.Get(id);
        inc.Remediations.Count.ShouldBe(2);
        inc.Remediations.Single(r => r.Attempt == 1).Status.ShouldBe(RemediationStatus.ValidationFailed);
        inc.Evidence.ShouldContain(e => e.Source == EvidenceSources.Sandbox);
        h.Remediation.Calls[1].Evidence.ShouldContain(e => e.Source == EvidenceSources.Sandbox);
        h.Remediation.Calls[1].Attempt.ShouldBe(2);
    }

    [Fact]
    [Trait("Id", "AI-T85")]
    public async Task SandboxFailsEveryTime_EscalatesAfterMaxAttempts()
    {
        var h = new OrchestrationHarness();
        h.Sandbox.Default = ValidationOutcome.Failed;
        var id = await h.NewIncidentAsync();
        await h.RunUntilAsync(id, IncidentState.Escalated, 60);

        h.Sandbox.Requests.Count.ShouldBe(h.Options.cfgMaxAttempts);
        h.Get(id).Remediations.Count.ShouldBe(h.Options.cfgMaxAttempts);
    }

    [Fact]
    [Trait("Id", "AI-T86")]
    public async Task SandboxInconclusive_Escalates()
    {
        var h = new OrchestrationHarness();
        h.Sandbox.Default = ValidationOutcome.Inconclusive;
        var id = await h.NewIncidentAsync();
        await h.RunUntilAsync(id, IncidentState.Escalated);
    }

    [Fact]
    [Trait("Id", "AI-T87")]
    public async Task Rejection_RecordsReviewFeedback_AndRegenerates()
    {
        var h = new OrchestrationHarness();
        var id = await h.AwaitingApprovalAsync();
        await h.RejectAsync(id, "Please dispose the command as well");
        await h.RunUntilAsync(id, IncidentState.AwaitingApproval);

        var inc = h.Get(id);
        inc.Remediations.Single(r => r.Attempt == 1).Status.ShouldBe(RemediationStatus.Rejected);
        inc.Evidence.ShouldContain(e => e.Source == EvidenceSources.Review && e.Content.Contains("dispose the command"));
        h.Remediation.Calls.Count.ShouldBe(2);
    }

    [Fact]
    [Trait("Id", "AI-T88")]
    public async Task Approval_OfStaleRemediation_IsIgnored()
    {
        var h = new OrchestrationHarness();
        var id = await h.AwaitingApprovalAsync();
        var first = h.Latest(id).Id;
        await h.RejectAsync(id);
        await h.RunUntilAsync(id, IncidentState.AwaitingApproval);

        await h.Sut.OnApprovalAsync(first, ApprovalDecision.Approved, CancellationToken.None);

        h.State(id).ShouldBe(IncidentState.AwaitingApproval);
        h.Gateway.Opened.ShouldBeEmpty();
    }

    [Fact]
    [Trait("Id", "AI-T89")]
    public async Task Approval_UnknownRemediation_DoesNothing()
    {
        var h = new OrchestrationHarness();
        await h.Sut.OnApprovalAsync(Guid.NewGuid(), ApprovalDecision.Approved, CancellationToken.None);
        h.Events.Events.ShouldBeEmpty();
    }

    [Fact]
    [Trait("Id", "AI-T90")]
    public async Task Approval_Duplicate_OpensOnePullRequest()
    {
        var h = new OrchestrationHarness();
        var id = await h.AwaitingApprovalAsync();
        await h.ApproveAsync(id);
        await h.ApproveAsync(id);

        h.Gateway.Opened.ShouldHaveSingleItem();
        h.State(id).ShouldBe(IncidentState.PullRequestOpened);
        h.Latest(id).Status.ShouldBe(RemediationStatus.PullRequestOpened);
    }

    [Fact]
    [Trait("Id", "AI-T91")]
    public async Task CiFailure_RecordsFeedback_AndRetries()
    {
        var h = new OrchestrationHarness();
        var id = await h.AwaitingApprovalAsync();
        await h.ApproveAsync(id);
        await h.CiAsync(id, PipelineConclusion.Failure);

        h.State(id).ShouldBe(IncidentState.Remediating);
        h.Get(id).Evidence.ShouldContain(e => e.Source == EvidenceSources.Ci);
    }

    [Fact]
    [Trait("Id", "AI-T92")]
    public async Task CiEvents_InProgressThenDuplicateSuccess_AreIdempotent()
    {
        var h = new OrchestrationHarness();
        var id = await h.AwaitingApprovalAsync();
        await h.ApproveAsync(id);
        await h.PipelineAsync(id, h.Options.cfgCiWorkflow, PipelineRunStatus.InProgress, null);
        h.State(id).ShouldBe(IncidentState.CIRunning);
        await h.CiAsync(id, PipelineConclusion.Success);
        await h.CiAsync(id, PipelineConclusion.Success);
        h.State(id).ShouldBe(IncidentState.DeployingStaging);
    }

    [Fact]
    [Trait("Id", "AI-T93")]
    public async Task CiJobLevelFailure_IsIgnored()
    {
        var h = new OrchestrationHarness();
        var id = await h.AwaitingApprovalAsync();
        await h.ApproveAsync(id);
        await h.PipelineAsync(id, h.Options.cfgCiWorkflow, PipelineRunStatus.Completed, PipelineConclusion.Failure, "lint");
        h.State(id).ShouldBe(IncidentState.PullRequestOpened);
    }

    [Fact]
    [Trait("Id", "AI-T94")]
    public async Task PipelineEvent_WithoutRemediation_DoesNothing()
    {
        var h = new OrchestrationHarness();
        await h.Sut.OnPipelineEventAsync(new PipelineEvent("d1", 1, "payments-ci", null, PipelineRunStatus.Completed,
            PipelineConclusion.Success, "url", null, null, h.Clock.UtcNow), CancellationToken.None);
        h.Events.Events.ShouldBeEmpty();
    }

    [Fact]
    [Trait("Id", "AI-T95")]
    public async Task StagingDeploy_MissedCiWebhook_FastForwards()
    {
        var h = new OrchestrationHarness();
        var id = await h.AwaitingApprovalAsync();
        await h.ApproveAsync(id);
        await h.DeployAsync(id, "staging");
        h.State(id).ShouldBe(IncidentState.VerifyingStaging);
        h.Jobs.Scheduled.Last().NotBefore.ShouldBe(h.Clock.UtcNow.AddSeconds(h.Options.cfgVerifyPollSecs));
    }

    [Fact]
    [Trait("Id", "AI-T96")]
    public async Task StagingPending_RequeuesWithoutVerdict()
    {
        var h = new OrchestrationHarness();
        var id = await h.AwaitingApprovalAsync();
        await h.ApproveAsync(id);
        await h.CiAsync(id, PipelineConclusion.Success);
        await h.DeployAsync(id, "staging");
        h.Verifier.Then(VerificationResultKind.Pending);
        var jobs = h.Jobs.Scheduled.Count;

        await h.RunAsync(id);

        h.State(id).ShouldBe(IncidentState.VerifyingStaging);
        h.Jobs.Scheduled.Count.ShouldBe(jobs + 1);
        h.Events.OfType(IncidentEventTypes.DeploymentVerified).ShouldBeEmpty();
    }

    [Fact]
    [Trait("Id", "AI-T97")]
    public async Task StagingFailed_IsRegression_AndEscalates()
    {
        var h = new OrchestrationHarness();
        var id = await h.AwaitingApprovalAsync();
        await h.ApproveAsync(id);
        await h.CiAsync(id, PipelineConclusion.Success);
        await h.DeployAsync(id, "staging");
        h.Verifier.Then(VerificationResultKind.Failed);
        await h.RunAsync(id);
        h.State(id).ShouldBe(IncidentState.Escalated);
        h.Events.OfType(IncidentEventTypes.IncidentStateChanged).Select(Payload)
            .ShouldContain(p => p.GetProperty("to").GetString() == "StagingRegression");
    }

    [Fact]
    [Trait("Id", "AI-T98")]
    public async Task StagingInconclusive_BeforeDeadline_Waits_AfterDeadline_Escalates()
    {
        var h = new OrchestrationHarness();
        var id = await h.AwaitingApprovalAsync();
        await h.ApproveAsync(id);
        await h.CiAsync(id, PipelineConclusion.Success);
        await h.DeployAsync(id, "staging");
        h.Verifier.Default = VerificationResultKind.Inconclusive;

        await h.RunAsync(id);
        h.State(id).ShouldBe(IncidentState.VerifyingStaging);

        h.Clock.Advance(TimeSpan.FromSeconds(h.Options.cfgVerifyDeadlineSecs + 1));
        await h.RunAsync(id);
        h.State(id).ShouldBe(IncidentState.Escalated);
    }

    [Fact]
    [Trait("Id", "AI-T99")]
    public async Task RecoveryFailed_WaitsForRollbackDecision_ThenRollsBackAndEscalates()
    {
        var h = new OrchestrationHarness();
        var id = await h.AwaitingApprovalAsync();
        await h.ApproveAsync(id);
        await h.CiAsync(id, PipelineConclusion.Success);
        await h.DeployAsync(id, "staging");
        await h.RunAsync(id);
        await h.PipelineAsync(id, h.Options.cfgCdWorkflow, PipelineRunStatus.InProgress, null, h.Options.cfgProductionJob);
        await h.DeployAsync(id, "production");
        h.Verifier.Then(VerificationResultKind.Failed);
        await h.RunAsync(id);
        h.State(id).ShouldBe(IncidentState.VerifyingRecovery);
        h.Rollbacks.Calls.Count.ShouldBe(1);
        h.Rollbacks.Calls[0].Environment.ShouldBe("production");
        h.Rollbacks.Calls[0].Reason.ShouldContain("recovery not confirmed");

        await h.RunAsync(id);
        h.Verifier.Calls.Count.ShouldBe(2);
        h.Rollbacks.Calls.Count.ShouldBe(1);

        var inc = h.Get(id);
        var rollback = new Remediation
        {
            Id = Guid.NewGuid(), IncidentId = id, Kind = RemediationKind.Rollback, Diff = string.Empty, Explanation = "roll back",
            Risks = string.Empty, Attempt = 1, Status = RemediationStatus.Proposed, CreatedAt = h.Clock.UtcNow,
        };
        inc.Remediations.Add(rollback);
        await h.Store.SaveAsync(inc, CancellationToken.None);

        await h.Sut.OnApprovalAsync(rollback.Id, ApprovalDecision.Approved, CancellationToken.None);
        h.State(id).ShouldBe(IncidentState.RollingBack);

        await h.DeployAsync(id, "production", DeploymentType.Rollback);
        h.State(id).ShouldBe(IncidentState.Escalated);
    }

    [Fact]
    [Trait("Id", "AI-T99b")]
    public async Task RecoveryFailed_ThenHotfixRedeploy_IsReverified_AndResolves()
    {
        var h = new OrchestrationHarness();
        var id = await h.AwaitingApprovalAsync();
        await h.ApproveAsync(id);
        await h.CiAsync(id, PipelineConclusion.Success);
        await h.DeployAsync(id, "staging");
        await h.RunAsync(id);
        await h.DeployAsync(id, "production");
        h.Verifier.Then(VerificationResultKind.Failed);
        await h.RunAsync(id);
        h.State(id).ShouldBe(IncidentState.VerifyingRecovery);

        h.Clock.Advance(TimeSpan.FromMinutes(5));
        var hotfix = await h.DeployAsync(id, "production");
        await h.RunAsync(id);

        h.State(id).ShouldBe(IncidentState.Resolved);
        h.Verifier.Calls.Last().ShouldBe(hotfix.Id);
    }

    [Fact]
    [Trait("Id", "AI-T99c")]
    public async Task StagingRedeploy_WhileVerifying_VerifiesNewestDeployment()
    {
        var h = new OrchestrationHarness();
        var id = await h.AwaitingApprovalAsync();
        await h.ApproveAsync(id);
        await h.CiAsync(id, PipelineConclusion.Success);
        await h.DeployAsync(id, "staging");
        h.Clock.Advance(TimeSpan.FromSeconds(30));
        var second = await h.DeployAsync(id, "staging");
        await h.RunAsync(id);

        h.State(id).ShouldBe(IncidentState.AwaitingProductionApproval);
        h.Verifier.Calls.ShouldBe([second.Id]);
    }

    [Fact]
    [Trait("Id", "AI-T99d")]
    public async Task PullRequestBody_IsBounded_AndCarriesMarker()
    {
        var h = new OrchestrationHarness();
        h.CodeAnalysis.Default = ctx => Ok(AgentNames.CodeAnalysis, "found",
            Finding(FindingKind.RootCause, ctx, new string('r', 50_000)),
            Finding(FindingKind.CodeLocation, ctx, "demo/PaymentsApi/src/Services/PaymentProcessor.cs:Process`Async lines 40-44"));
        var id = await h.AwaitingApprovalAsync();
        await h.ApproveAsync(id);

        var body = h.Gateway.Opened.ShouldHaveSingleItem().Body;
        body.Length.ShouldBeLessThan(10_000);
        body.ShouldContain($"sentinel:remediation={h.Latest(id).Id}");
        body.ShouldNotContain("Process`Async");
    }

    [Fact]
    [Trait("Id", "AI-T100")]
    public async Task AgentBudget_Exhausted_Halts()
    {
        var h = new OrchestrationHarness(new OrchestrationOptions { cfgMaxAgentRuns = 2 });
        var id = await h.NewIncidentAsync();
        await h.RunUntilAsync(id, IncidentState.Escalated);
        h.Get(id).Investigations.SelectMany(i => i.AgentRuns).ToList().Count.ShouldBe(2);
    }

    [Fact]
    [Trait("Id", "AI-T101")]
    public async Task EveryPublishedEventPayload_IsUnder16Kb_AndValidJson()
    {
        var h = new OrchestrationHarness();
        h.Investigation.Default = ctx => Ok(AgentNames.Investigation, new string('x', 50_000));
        var id = await h.ResolvedAsync();
        h.Events.Events.ShouldAllBe(e => System.Text.Encoding.UTF8.GetByteCount(e.Payload) <= 16 * 1024);
        _ = id;
    }
}
