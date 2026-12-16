using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using Sentinel.Agents.Llm;
using Sentinel.Application.Orchestration;
using Sentinel.Contracts;
using Sentinel.Domain;
using Sentinel.Domain.Entities;
using Sentinel.Infrastructure.Fakes;

namespace Sentinel.ContractTests.Contracts;

[Trait("Category", "Contract")]
public sealed class DevTwoContracts
{
    [Fact]
    [Trait("Id", "CT-11")]
    public async Task LlmProvider_Replay_IsDeterministic()
    {
        var sut1 = new ReplayLlmProvider();
        var sut2 = new ReplayLlmProvider();

        var agents = new[] { "InvestigationAgent", "DiagnosisAgent", "CodeAnalysisAgent", "RemediationAgent", "VerificationAgent" };
        foreach (var name in agents)
        {
            var r1 = await sut1.CompleteAsync(new LlmRequest(name, "prompt"), CancellationToken.None);
            var r2 = await sut2.CompleteAsync(new LlmRequest(name, "prompt"), CancellationToken.None);
            r1.Content.ShouldBe(r2.Content, $"Agent '{name}' response content should be identical across instances");
            r1.Model.ShouldBe(r2.Model);
            r1.InputTokens.ShouldBe(r2.InputTokens);
            r1.OutputTokens.ShouldBe(r2.OutputTokens);
        }
    }

    [Fact]
    [Trait("Id", "CT-12")]
    public async Task Orchestrator_StartInvestigationTwice_IsIdempotent()
    {
        var store = new InMemoryIncidentStore();
        var evts = new RecordingEventPublisher();
        var jobs = new FakeJobScheduler();
        var agent = Substitute.For<IIncidentAgent>();
        agent.Name.Returns("InvestigationAgent");
        agent.ExecuteAsync(Arg.Any<AgentContext>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new AgentResult("InvestigationAgent", true, "ok", [], [], [])));
        var services = Substitute.For<IServiceDirectory>();
        services.GetAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(new ServiceContext("payments-api", Guid.NewGuid().ToString()));
        var sut = new IncidentOrchestrator(
            store, evts, jobs, [agent],
            Substitute.For<ISandboxRunner>(),
            Substitute.For<IPipelineGateway>(),
            Substitute.For<IDeploymentVerifier>(),
            Substitute.For<IDeploymentCatalog>(),
            Substitute.For<IIncidentLocator>(),
            services,
            new LlmUsageMeter(),
            new ManualClock(),
            Options.Create(new OrchestrationOptions()),
            NullLogger<IncidentOrchestrator>.Instance);

        var inc = new Incident
        {
            Id = Guid.NewGuid(), Key = "INC-CT12", State = IncidentState.Detected,
            Title = "Contract test", ServiceId = Guid.NewGuid(), StartedAt = DateTimeOffset.UtcNow,
        };
        await store.SaveAsync(inc, CancellationToken.None);

        await sut.StartInvestigationAsync(inc.Id, CancellationToken.None);
        (await store.GetAsync(inc.Id, CancellationToken.None))!.State.ShouldBe(IncidentState.Investigating);

        await sut.StartInvestigationAsync(inc.Id, CancellationToken.None);

        evts.Events.Count(e => e.Type == IncidentEventTypes.InvestigationStarted).ShouldBe(1);
        await agent.Received(1).ExecuteAsync(Arg.Any<AgentContext>(), Arg.Any<CancellationToken>());
    }
}

file sealed class FakeJobScheduler : IJobScheduler
{
    public Task<Guid> EnqueueAsync(string kind, Guid? incidentId, System.Text.Json.JsonElement? payload, DateTimeOffset? notBefore, CancellationToken ct)
        => Task.FromResult(Guid.NewGuid());
}
