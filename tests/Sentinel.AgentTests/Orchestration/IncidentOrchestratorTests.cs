using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Sentinel.AgentTests.Fakes;
using Sentinel.Application.Orchestration;
using Sentinel.Contracts;
using Sentinel.Domain;
using Sentinel.Domain.Entities;

namespace Sentinel.AgentTests.Orchestration;

[Trait("Category", "Agent")]
public sealed class IncidentOrchestratorTests
{
    private static (IncidentOrchestrator sut, InMemoryIncidentStore store, RecordingEventPublisher events, NullJobScheduler jobs) Build(
        IEnumerable<IIncidentAgent>? agents = null)
    {
        var store = new InMemoryIncidentStore();
        var evts = new RecordingEventPublisher();
        var jobs = new NullJobScheduler();
        agents ??= [];
        var sut = new IncidentOrchestrator(
            store, evts, jobs,
            agents,
            Substitute.For<ISandboxRunner>(),
            Substitute.For<IPipelineGateway>(),
            Substitute.For<ITelemetryQuery>(),
            Substitute.For<IRepositoryReader>(),
            Substitute.For<IDeploymentVerifier>(),
            new ManualClock(),
            NullLogger<IncidentOrchestrator>.Instance);
        return (sut, store, evts, jobs);
    }

    private static async Task<Incident> SaveDetected(InMemoryIncidentStore store, string key = "INC-1042")
    {
        var inc = IncidentFactory.Make(key, IncidentState.Detected);
        await store.SaveAsync(inc, CancellationToken.None);
        return inc;
    }

    [Fact]
    [Trait("Id", "AI-T70")]
    public async Task StartInvestigationAsync_MissingIncident_Throws()
    {
        var (sut, _, _, _) = Build();
        await Should.ThrowAsync<NotFoundException>(() => sut.StartInvestigationAsync(Guid.NewGuid(), CancellationToken.None));
    }

    [Fact]
    [Trait("Id", "AI-T71")]
    public async Task StartInvestigationAsync_Detected_TransitionsToInvestigating()
    {
        var (sut, store, _, _) = Build();
        var inc = await SaveDetected(store);
        await sut.StartInvestigationAsync(inc.Id, CancellationToken.None);
        var loaded = await store.GetAsync(inc.Id, CancellationToken.None);
        loaded!.State.ShouldBe(IncidentState.Investigating);
    }

    [Fact]
    [Trait("Id", "AI-T72")]
    public async Task StartInvestigationAsync_Detected_PublishesStateChangedAndInvestigationStarted()
    {
        var (sut, store, evts, _) = Build();
        var inc = await SaveDetected(store);
        await sut.StartInvestigationAsync(inc.Id, CancellationToken.None);
        evts.OfType(IncidentEventTypes.IncidentStateChanged).ShouldHaveSingleItem();
        evts.OfType(IncidentEventTypes.InvestigationStarted).ShouldHaveSingleItem();
    }

    [Fact]
    [Trait("Id", "AI-T73")]
    public async Task StartInvestigationAsync_Detected_SchedulesNextJob()
    {
        var (sut, store, _, jobs) = Build();
        var inc = await SaveDetected(store);
        await sut.StartInvestigationAsync(inc.Id, CancellationToken.None);
        jobs.Scheduled.ShouldHaveSingleItem();
        jobs.Scheduled[0].Kind.ShouldBe(JobKinds.IncidentRun);
    }

    [Fact]
    [Trait("Id", "AI-T74")]
    public async Task StartInvestigationAsync_Investigating_RunsInvestigationAgent()
    {
        var agent = Substitute.For<IIncidentAgent>();
        agent.Name.Returns("InvestigationAgent");
        agent.ExecuteAsync(Arg.Any<AgentContext>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new AgentResult("InvestigationAgent", true, "ok", [], [], ["diagnose"])));

        var (sut, store, evts, _) = Build(new[] { agent });
        var inc = IncidentFactory.Make("INC-X", IncidentState.Investigating);
        inc.Investigations.Add(new Investigation { Id = Guid.NewGuid(), IncidentId = inc.Id, Status = InvestigationStatus.Running, StartedAt = DateTimeOffset.UtcNow });
        await store.SaveAsync(inc, CancellationToken.None);

        await sut.StartInvestigationAsync(inc.Id, CancellationToken.None);

        await agent.Received(1).ExecuteAsync(Arg.Any<AgentContext>(), Arg.Any<CancellationToken>());
        var loaded = await store.GetAsync(inc.Id, CancellationToken.None);
        loaded!.State.ShouldBe(IncidentState.Diagnosing);
    }

    [Fact]
    [Trait("Id", "AI-T75")]
    public async Task StartInvestigationAsync_InvestigationFails_Escalates()
    {
        var agent = Substitute.For<IIncidentAgent>();
        agent.Name.Returns("InvestigationAgent");
        agent.ExecuteAsync(Arg.Any<AgentContext>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new AgentResult("InvestigationAgent", false, "fail", [], [], [])));

        var (sut, store, evts, _) = Build(new[] { agent });
        var inc = IncidentFactory.Make("INC-Y", IncidentState.Investigating);
        inc.Investigations.Add(new Investigation { Id = Guid.NewGuid(), IncidentId = inc.Id, Status = InvestigationStatus.Running, StartedAt = DateTimeOffset.UtcNow });
        await store.SaveAsync(inc, CancellationToken.None);

        await sut.StartInvestigationAsync(inc.Id, CancellationToken.None);

        var loaded = await store.GetAsync(inc.Id, CancellationToken.None);
        loaded!.State.ShouldBe(IncidentState.Escalated);
        evts.OfType(IncidentEventTypes.IncidentEscalated).ShouldHaveSingleItem();
    }

    [Fact]
    [Trait("Id", "AI-T76")]
    public async Task StartInvestigationAsync_DiagnosisFails_TransitionsToNeedsHumanInvestigation()
    {
        var agent = Substitute.For<IIncidentAgent>();
        agent.Name.Returns("DiagnosisAgent");
        agent.ExecuteAsync(Arg.Any<AgentContext>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new AgentResult("DiagnosisAgent", false, "fail", [], [], [])));

        var (sut, store, _, _) = Build(new[] { agent });
        var inc = IncidentFactory.Make("INC-Z", IncidentState.Diagnosing);
        inc.Investigations.Add(new Investigation { Id = Guid.NewGuid(), IncidentId = inc.Id, Status = InvestigationStatus.Running, StartedAt = DateTimeOffset.UtcNow });
        await store.SaveAsync(inc, CancellationToken.None);

        await sut.StartInvestigationAsync(inc.Id, CancellationToken.None);

        var loaded = await store.GetAsync(inc.Id, CancellationToken.None);
        loaded!.State.ShouldBe(IncidentState.NeedsHumanInvestigation);
    }

    [Fact]
    [Trait("Id", "AI-T77")]
    public async Task StartInvestigationAsync_AgentPublishesStartedAndCompleted()
    {
        var agent = Substitute.For<IIncidentAgent>();
        agent.Name.Returns("InvestigationAgent");
        agent.ExecuteAsync(Arg.Any<AgentContext>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new AgentResult("InvestigationAgent", true, "ok", [], [], [])));

        var (sut, store, evts, _) = Build(new[] { agent });
        var inc = IncidentFactory.Make("INC-A", IncidentState.Investigating);
        inc.Investigations.Add(new Investigation { Id = Guid.NewGuid(), IncidentId = inc.Id, Status = InvestigationStatus.Running, StartedAt = DateTimeOffset.UtcNow });
        await store.SaveAsync(inc, CancellationToken.None);

        await sut.StartInvestigationAsync(inc.Id, CancellationToken.None);

        evts.OfType(IncidentEventTypes.AgentStarted).ShouldHaveSingleItem();
        evts.OfType(IncidentEventTypes.AgentCompleted).ShouldHaveSingleItem();
    }

    [Fact]
    [Trait("Id", "AI-T78")]
    public async Task EscalateAsync_PublishesLastStateBeforeTransition()
    {
        var agent = Substitute.For<IIncidentAgent>();
        agent.Name.Returns("InvestigationAgent");
        agent.ExecuteAsync(Arg.Any<AgentContext>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new AgentResult("InvestigationAgent", false, "fail", [], [], [])));

        var (sut, store, evts, _) = Build(new[] { agent });
        var inc = IncidentFactory.Make("INC-ESC", IncidentState.Investigating);
        inc.Investigations.Add(new Investigation { Id = Guid.NewGuid(), IncidentId = inc.Id, Status = InvestigationStatus.Running, StartedAt = DateTimeOffset.UtcNow });
        await store.SaveAsync(inc, CancellationToken.None);

        await sut.StartInvestigationAsync(inc.Id, CancellationToken.None);

        var escalated = evts.OfType(IncidentEventTypes.IncidentEscalated).Single();
        var payload = JsonDocument.Parse(escalated.Payload).RootElement;
        payload.GetProperty("lastState").GetString().ShouldBe("Investigating");
    }

    [Fact]
    [Trait("Id", "CT-12")]
    public async Task StartInvestigationAsync_CalledTwice_IsIdempotent()
    {
        var agent = Substitute.For<IIncidentAgent>();
        agent.Name.Returns("InvestigationAgent");
        agent.ExecuteAsync(Arg.Any<AgentContext>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new AgentResult("InvestigationAgent", true, "ok", [], [], [])));
        var (sut, store, evts, _) = Build(new[] { agent });
        var inc = await SaveDetected(store);
        await sut.StartInvestigationAsync(inc.Id, CancellationToken.None);
        await sut.StartInvestigationAsync(inc.Id, CancellationToken.None);
        evts.OfType(IncidentEventTypes.InvestigationStarted).ShouldHaveSingleItem();
        await agent.Received(1).ExecuteAsync(Arg.Any<AgentContext>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    [Trait("Id", "AI-T80")]
    public async Task OnApprovalAsync_NullRemediationLookup_ReturnsEarly()
    {
        var (sut, _, evts, _) = Build();
        await sut.OnApprovalAsync(Guid.NewGuid(), ApprovalDecision.Approved, CancellationToken.None);
        evts.Events.Count.ShouldBe(0);
    }

    [Fact]
    [Trait("Id", "AI-T81")]
    public async Task OnPipelineEventAsync_NullRemediationId_ReturnsEarly()
    {
        var (sut, _, evts, _) = Build();
        var evt = new PipelineEvent("d1", 1, "pr", null, PipelineRunStatus.Completed, PipelineConclusion.Success, "url", null, null, DateTimeOffset.UtcNow);
        await sut.OnPipelineEventAsync(evt, CancellationToken.None);
        evts.Events.Count.ShouldBe(0);
    }

    [Fact]
    [Trait("Id", "AI-T82")]
    public async Task EventSequences_AreGapFreePerIncident()
    {
        var (sut, store, evts, _) = Build();
        var inc = await SaveDetected(store);
        await sut.StartInvestigationAsync(inc.Id, CancellationToken.None);
        var incEvents = evts.Events.Where(e => e.IncidentId == inc.Id).ToList();
        for (var i = 0; i < incEvents.Count; i++)
            incEvents[i].Sequence.ShouldBe(i + 1);
    }

    [Fact]
    [Trait("Id", "AI-T83")]
    public async Task StartInvestigationAsync_RemediatingState_RunsRemediationAgent()
    {
        var agent = Substitute.For<IIncidentAgent>();
        agent.Name.Returns("RemediationAgent");
        agent.ExecuteAsync(Arg.Any<AgentContext>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new AgentResult("RemediationAgent", true,
                JsonSerializer.Serialize(new { succeeded = true, summary = "fix", diff = "--- a/demo/PaymentsApi/src/X.cs\n+++ b/demo/PaymentsApi/src/X.cs\n@@ -1 +1 @@\n-old\n+new", risks = "none" }),
                [], [], ["validate"])));

        var (sut, store, _, _) = Build(new[] { agent });
        var inc = IncidentFactory.Make("INC-REM", IncidentState.Remediating);
        inc.Investigations.Add(new Investigation { Id = Guid.NewGuid(), IncidentId = inc.Id, Status = InvestigationStatus.Running, StartedAt = DateTimeOffset.UtcNow });
        await store.SaveAsync(inc, CancellationToken.None);

        await sut.StartInvestigationAsync(inc.Id, CancellationToken.None);

        await agent.Received(1).ExecuteAsync(Arg.Any<AgentContext>(), Arg.Any<CancellationToken>());
        var loaded = await store.GetAsync(inc.Id, CancellationToken.None);
        loaded!.State.ShouldBe(IncidentState.Validating);
    }

    [Fact]
    [Trait("Id", "AI-T84")]
    public async Task StartInvestigationAsync_ValidationPassed_TransitionsToAwaitingApproval()
    {
        var sbx = Substitute.For<ISandboxRunner>();
        sbx.RunAsync(Arg.Any<SandboxRequest>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new SandboxResult(ValidationOutcome.Passed, 5, 0, 0, [], "ok", 1200)));

        var store = new InMemoryIncidentStore();
        var evts = new RecordingEventPublisher();
        var jobs = new NullJobScheduler();
        var sut = new IncidentOrchestrator(
            store, evts, jobs, [],
            sbx,
            Substitute.For<IPipelineGateway>(),
            Substitute.For<ITelemetryQuery>(),
            Substitute.For<IRepositoryReader>(),
            Substitute.For<IDeploymentVerifier>(),
            new ManualClock(),
            NullLogger<IncidentOrchestrator>.Instance);

        var inc = IncidentFactory.Make("INC-VAL", IncidentState.Validating);
        inc.Investigations.Add(new Investigation { Id = Guid.NewGuid(), IncidentId = inc.Id, Status = InvestigationStatus.Running, StartedAt = DateTimeOffset.UtcNow });
        inc.Remediations.Add(new Remediation
        {
            Id = Guid.NewGuid(), IncidentId = inc.Id, Kind = RemediationKind.CodePatch,
            Diff = "diff", Explanation = "fix", Risks = "none", Attempt = 1,
            Status = RemediationStatus.Proposed, BranchName = "sentinel/fix-INC-VAL", CreatedAt = DateTimeOffset.UtcNow,
        });
        await store.SaveAsync(inc, CancellationToken.None);

        await sut.StartInvestigationAsync(inc.Id, CancellationToken.None);

        var loaded = await store.GetAsync(inc.Id, CancellationToken.None);
        loaded!.State.ShouldBe(IncidentState.AwaitingApproval);
        evts.OfType(IncidentEventTypes.ApprovalRequired).ShouldHaveSingleItem();
    }
}
