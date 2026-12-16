using System.Text.Json;
using Sentinel.AgentTests.Fakes;
using Sentinel.Application.Orchestration;
using Sentinel.Contracts;
using Sentinel.Domain;
using Sentinel.Domain.Entities;

namespace Sentinel.AgentTests.Orchestration;

/// <summary>PL-24: a failed deployment, rollback or fix pull request hands the incident to a human, and a re-run carries on.</summary>
[Trait("Category", "Agent")]
[Trait("Id", "PL-24")]
public sealed class FailedDeliveryTests
{
    private const string Url = "https://github.com/acme/payments/actions/runs/99";

    [Theory]
    [InlineData(IncidentState.DeployingStaging, PipelineConclusion.Failure, "The staging deployment failed")]
    [InlineData(IncidentState.DeployingStaging, PipelineConclusion.Cancelled, "The staging deployment was cancelled")]
    [InlineData(IncidentState.AwaitingProductionApproval, PipelineConclusion.Failure, "The production deployment was turned down")]
    [InlineData(IncidentState.DeployingProduction, PipelineConclusion.TimedOut, "The production deployment timed out")]
    public async Task DeploymentRun_Fails_EscalatesWithTheRunAndCanBeClosed(IncidentState state, PipelineConclusion conclusion, string reason)
    {
        var h = new OrchestrationHarness();
        var id = await AtAsync(h, state);

        await RunEventAsync(h, id, PipelineRunStatus.Completed, conclusion);

        var incident = h.Get(id);
        incident.State.ShouldBe(IncidentState.Escalated);
        incident.FailedDeliveryState.ShouldBe(state);
        IncidentTransitions.IsAllowed(incident.State, IncidentState.Closed).ShouldBeTrue();
        var told = LastReason(h);
        told.ShouldStartWith(reason);
        told.ShouldContain(Url);
        JsonDocument.Parse(incident.Evidence.Single(e => e.Source == EvidenceSources.Delivery).Content).RootElement.GetProperty("conclusion").GetString().ShouldBe(conclusion.ToString());
    }

    [Fact]
    public async Task DeploymentJob_Fails_WaitsForTheRunItself()
    {
        var h = new OrchestrationHarness();
        var id = await AtAsync(h, IncidentState.DeployingStaging);

        await h.PipelineAsync(id, h.Options.cfgCdWorkflow, PipelineRunStatus.Completed, PipelineConclusion.Failure, "staging");

        h.State(id).ShouldBe(IncidentState.DeployingStaging);
    }

    [Theory]
    [InlineData(IncidentState.DeployingStaging)]
    [InlineData(IncidentState.AwaitingProductionApproval)]
    [InlineData(IncidentState.DeployingProduction)]
    public async Task FailedRun_RerunInGitHub_CarriesOnAndResolves(IncidentState failedIn)
    {
        var h = new OrchestrationHarness();
        var id = await AtAsync(h, failedIn);
        await RunEventAsync(h, id, PipelineRunStatus.Completed, PipelineConclusion.Failure);

        await RunEventAsync(h, id, PipelineRunStatus.InProgress, null, attempt: 2);
        h.State(id).ShouldBe(failedIn);
        h.Get(id).FailedDeliveryState.ShouldBeNull();

        if (failedIn == IncidentState.DeployingStaging)
        {
            await h.DeployAsync(id, "staging");
            await h.RunAsync(id);
        }

        await h.DeployAsync(id, "production");
        await h.RunAsync(id);
        h.State(id).ShouldBe(IncidentState.Resolved);
    }

    [Fact]
    public async Task FailedRun_FailsAgainOnRerun_EscalatesAgain()
    {
        var h = new OrchestrationHarness();
        var id = await AtAsync(h, IncidentState.DeployingStaging);
        await RunEventAsync(h, id, PipelineRunStatus.Completed, PipelineConclusion.Failure);
        await RunEventAsync(h, id, PipelineRunStatus.InProgress, null, attempt: 2);
        await RunEventAsync(h, id, PipelineRunStatus.Completed, PipelineConclusion.Failure, attempt: 2);

        h.State(id).ShouldBe(IncidentState.Escalated);
        h.Get(id).Evidence.Count(e => e.Source == EvidenceSources.Delivery).ShouldBe(2);
    }

    [Fact]
    public async Task FailedRun_DeploymentArrivesWithoutTheRerunEvent_CarriesOn()
    {
        var h = new OrchestrationHarness();
        var id = await AtAsync(h, IncidentState.DeployingStaging);
        await RunEventAsync(h, id, PipelineRunStatus.Completed, PipelineConclusion.Failure);

        await h.DeployAsync(id, "staging");

        h.State(id).ShouldBe(IncidentState.VerifyingStaging);
        h.Get(id).FailedDeliveryState.ShouldBeNull();
    }

    [Fact]
    public async Task EscalatedForAnotherReason_DeploymentOrRerun_ChangesNothing()
    {
        var h = new OrchestrationHarness();
        h.Verifier.Default = VerificationResultKind.Failed;
        var id = await AtAsync(h, IncidentState.DeployingStaging);
        await h.DeployAsync(id, "staging");
        await h.RunAsync(id);
        h.State(id).ShouldBe(IncidentState.Escalated);

        await RunEventAsync(h, id, PipelineRunStatus.Completed, PipelineConclusion.Failure); // the gate's own failure
        await RunEventAsync(h, id, PipelineRunStatus.InProgress, null, attempt: 2);
        await h.DeployAsync(id, "staging");

        h.State(id).ShouldBe(IncidentState.Escalated);
    }

    [Fact]
    public async Task RunFailsWhileStagingIsMeasured_PassedVerdictThenEscalates_AndRerunReachesProduction()
    {
        var h = new OrchestrationHarness();
        var id = await AtAsync(h, IncidentState.DeployingStaging);
        await h.DeployAsync(id, "staging");
        await RunEventAsync(h, id, PipelineRunStatus.Completed, PipelineConclusion.Cancelled);
        h.State(id).ShouldBe(IncidentState.VerifyingStaging);

        await h.RunAsync(id);
        h.State(id).ShouldBe(IncidentState.Escalated);
        LastReason(h).ShouldContain("failed in GitHub before production");

        await RunEventAsync(h, id, PipelineRunStatus.InProgress, null, attempt: 2);
        h.State(id).ShouldBe(IncidentState.AwaitingProductionApproval);
    }

    [Fact]
    public async Task FixPullRequest_ClosedUnmerged_EscalatesAndMergingItLaterCarriesOn()
    {
        var h = new OrchestrationHarness();
        var id = await h.AwaitingApprovalAsync();
        await h.ApproveAsync(id);

        await h.PipelineAsync(id, PipelineWorkflows.PullRequest, PipelineRunStatus.Completed, PipelineConclusion.Cancelled);
        h.State(id).ShouldBe(IncidentState.Escalated);
        LastReason(h).ShouldContain("closed without merging");

        await h.DeployAsync(id, "staging");
        h.State(id).ShouldBe(IncidentState.VerifyingStaging);
    }

    [Fact]
    public async Task FixPullRequest_CannotBeOpened_EscalatesAndCanBeClosed()
    {
        var h = new OrchestrationHarness();
        var id = await h.AwaitingApprovalAsync();
        var incident = h.Get(id);
        incident.State = IncidentState.Approved; // where a refused pull request leaves it
        await h.Store.SaveAsync(incident, CancellationToken.None);

        await h.PipelineAsync(id, PipelineWorkflows.PullRequest, PipelineRunStatus.Completed, PipelineConclusion.Failure);

        h.State(id).ShouldBe(IncidentState.Escalated);
        IncidentTransitions.IsAllowed(h.State(id), IncidentState.Closed).ShouldBeTrue();
        LastReason(h).ShouldContain("did not accept its pull request");
    }

    [Fact]
    public async Task FixPullRequest_Merged_ChangesNothing()
    {
        var h = new OrchestrationHarness();
        var id = await h.AwaitingApprovalAsync();
        await h.ApproveAsync(id);

        await h.PipelineAsync(id, PipelineWorkflows.PullRequest, PipelineRunStatus.Completed, PipelineConclusion.Success);

        h.State(id).ShouldBe(IncidentState.PullRequestOpened);
    }

    [Fact]
    public async Task Rollback_RunFails_EscalatesAndRerunFinishesIt()
    {
        var h = new OrchestrationHarness();
        var (id, rollback) = await RollingBackAsync(h);

        await RunEventAsync(h, id, PipelineRunStatus.Completed, PipelineConclusion.Failure, workflow: "orders-rollback", remediation: rollback);
        h.State(id).ShouldBe(IncidentState.Escalated);
        LastReason(h).ShouldStartWith("The rollback failed");

        await RunEventAsync(h, id, PipelineRunStatus.InProgress, null, attempt: 2, workflow: "orders-rollback", remediation: rollback);
        h.State(id).ShouldBe(IncidentState.RollingBack);

        await h.DeployAsync(id, "production", DeploymentType.Rollback);
        h.State(id).ShouldBe(IncidentState.Escalated);
        LastReason(h).ShouldContain("Production was rolled back");
        h.Get(id).FailedDeliveryState.ShouldBeNull();
    }

    [Theory]
    [InlineData("production", IncidentState.Escalated)]
    [InlineData("staging", IncidentState.VerifyingRecovery)]
    public async Task RollbackDeployment_BeforeItsApprovalEvent_OnlyProductionEndsTheIncident(string environment, IncidentState expected)
    {
        var h = new OrchestrationHarness();
        h.Verifier.Default = VerificationResultKind.Failed;
        var id = await AtAsync(h, IncidentState.DeployingProduction);
        await h.DeployAsync(id, "production");

        await h.DeployAsync(id, environment, DeploymentType.Rollback);

        h.State(id).ShouldBe(expected);
    }

    private static async Task<(Guid Incident, Guid Rollback)> RollingBackAsync(OrchestrationHarness h)
    {
        var id = await AtAsync(h, IncidentState.DeployingProduction);
        h.Verifier.Default = VerificationResultKind.Failed;
        await h.DeployAsync(id, "production");
        await h.RunAsync(id);
        var incident = h.Get(id);
        var rollback = new Remediation { Id = Guid.NewGuid(), IncidentId = id, Kind = RemediationKind.Rollback, Status = RemediationStatus.Approved, CreatedAt = h.Clock.UtcNow };
        incident.Remediations.Add(rollback);
        await h.Store.SaveAsync(incident, CancellationToken.None);
        await h.Sut.OnApprovalAsync(rollback.Id, ApprovalDecision.Approved, CancellationToken.None);
        h.State(id).ShouldBe(IncidentState.RollingBack);
        return (id, rollback.Id);
    }

    private static async Task<Guid> AtAsync(OrchestrationHarness h, IncidentState state)
    {
        var id = await h.AwaitingApprovalAsync();
        await h.ApproveAsync(id);
        await h.CiAsync(id, PipelineConclusion.Success);
        if (state == IncidentState.DeployingStaging) return id;

        var verdict = h.Verifier.Default;
        h.Verifier.Default = VerificationResultKind.Passed;
        await h.DeployAsync(id, "staging");
        await h.RunAsync(id);
        h.Verifier.Default = verdict;
        if (state == IncidentState.DeployingProduction)
            await h.PipelineAsync(id, h.Options.cfgCdWorkflow, PipelineRunStatus.InProgress, null, h.Options.cfgProductionJob);
        h.State(id).ShouldBe(state);
        return id;
    }

    private static Task RunEventAsync(OrchestrationHarness h, Guid id, PipelineRunStatus status, PipelineConclusion? conclusion, int attempt = 1, string? workflow = null, Guid? remediation = null) =>
        h.Sut.OnPipelineEventAsync(new PipelineEvent($"d-{Guid.NewGuid()}", 99, workflow ?? h.Options.cfgCdWorkflow, null, status, conclusion, Url,
            "main", remediation ?? h.Latest(id).Id, h.Clock.UtcNow, attempt), CancellationToken.None);

    private static string LastReason(OrchestrationHarness h) =>
        JsonDocument.Parse(h.Events.OfType(IncidentEventTypes.IncidentStateChanged).Last(e => JsonDocument.Parse(e.Payload).RootElement.GetProperty("to").GetString() == nameof(IncidentState.Escalated)).Payload)
            .RootElement.GetProperty("reason").GetString()!;
}
