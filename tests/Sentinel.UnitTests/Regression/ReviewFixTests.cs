using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using NSubstitute;
using Sentinel.Api.Controllers;
using Sentinel.Application.Orchestration;
using Sentinel.Contracts;
using Sentinel.Domain;
using Sentinel.Infrastructure.Deployments;
using Sentinel.Infrastructure.Fakes;
using Sentinel.Infrastructure.Jobs;
using Sentinel.Infrastructure.Pipeline;
using Sentinel.Infrastructure.Remediations;
using Sentinel.Worker;
using Sentinel.Worker.Jobs;
using Sentinel.Worker.Orchestration;

namespace Sentinel.UnitTests.Regression;

[Trait("Category", "Unit")]
public sealed class ReviewFixTests
{
    private static PipelineObservation Observation(string delivery, PipelineRunStatus status, PipelineConclusion? conclusion) =>
        new(delivery, 42, "payments-ci", "build", status, conclusion, "https://example.test/run/42", "sentinel/fix-INC-1", null, DateTimeOffset.UnixEpoch);

    [Fact]
    public void IsRedelivery_SameDeliveryAndState_True() =>
        PipelineEventProcessor.IsRedelivery("d-1", PipelineRunStatus.Completed, PipelineConclusion.Failure,
            Observation("d-1", PipelineRunStatus.Completed, PipelineConclusion.Failure)).ShouldBeTrue();

    [Fact]
    public void IsRedelivery_OtherDelivery_False() =>
        PipelineEventProcessor.IsRedelivery("d-1", PipelineRunStatus.Completed, PipelineConclusion.Failure,
            Observation("d-2", PipelineRunStatus.Completed, PipelineConclusion.Failure)).ShouldBeFalse();

    [Fact]
    public void IsRedelivery_SameDeliveryDifferentConclusion_False() =>
        PipelineEventProcessor.IsRedelivery("d-1", PipelineRunStatus.Completed, PipelineConclusion.Failure,
            Observation("d-1", PipelineRunStatus.Completed, PipelineConclusion.Success)).ShouldBeFalse();

    [Fact]
    public void IsRedelivery_LongDeliveryIdStoredTruncated_True()
    {
        var longId = new string('x', 150);
        PipelineEventProcessor.IsRedelivery(longId[..100], PipelineRunStatus.InProgress, null,
            Observation(longId, PipelineRunStatus.InProgress, null)).ShouldBeTrue();
    }

    [Fact]
    public void DeploymentReportValidator_NullImageTag_ReturnsErrorInsteadOfThrowing()
    {
        var report = new DeploymentReport("payments-api", "staging", "1.4.3", "9c41e2d", null, DeploymentType.Fix, 1, null);
        var result = new DeploymentReportValidator().Validate(report);
        result.IsValid.ShouldBeFalse();
        result.Errors.ShouldContain(e => e.PropertyName == nameof(DeploymentReport.ImageTag));
    }

    [Fact]
    public void DeploymentReportValidator_TagWithoutVersion_Invalid() =>
        new DeploymentReportValidator().Validate(new DeploymentReport("payments-api", "staging", "1.4.3", "9c41e2d", "ghcr.io/acme/payments-api:9.9.9", DeploymentType.Fix, 1, null))
            .IsValid.ShouldBeFalse();

    [Fact]
    public void JobContext_Payload_IsParsedOnceAndStable()
    {
        var job = new JobContext(Guid.NewGuid(), "k", null, """{"a":1}""", 1, 1, null);
        var first = job.Payload!.Value;
        var second = job.Payload!.Value;
        first.GetProperty("a").GetInt32().ShouldBe(1);
        second.GetRawText().ShouldBe(first.GetRawText());
    }

    [Fact]
    public void JobContext_NullPayload_IsNull() =>
        new JobContext(Guid.NewGuid(), "k", null, null, 1, 1, null).Payload.ShouldBeNull();

    private static JobContext ApprovalJob(ApprovalDecision decision, string? kind, int attempt = 1)
    {
        var body = kind is null
            ? JsonSerializer.Serialize(new { remediationId = Guid.Parse("11111111-1111-1111-1111-111111111111"), decision = decision.ToString() })
            : JsonSerializer.Serialize(new { remediationId = Guid.Parse("11111111-1111-1111-1111-111111111111"), decision = decision.ToString(), kind });
        return new JobContext(Guid.NewGuid(), RemediationJobKinds.ApprovalRecorded, null, body, attempt, 1, null);
    }

    [Fact]
    public async Task ApprovalRecorded_RejectedRollback_NeverReachesOrchestrator()
    {
        var orchestrator = Substitute.For<IOrchestrator>();
        var handler = new ApprovalRecordedHandler(null!, Substitute.For<IPipelineGateway>(), orchestrator, Options.Create(new OrchestrationOptions()), Options.Create(new JobOptions()), new SystemClock());
        await handler.HandleAsync(ApprovalJob(ApprovalDecision.Rejected, nameof(RemediationKind.Rollback)), CancellationToken.None);
        await orchestrator.DidNotReceiveWithAnyArgs().OnApprovalAsync(default, default, default);
    }

    [Fact]
    public async Task ApprovalRecorded_CodePatch_ReachesOrchestrator()
    {
        var orchestrator = Substitute.For<IOrchestrator>();
        var handler = new ApprovalRecordedHandler(null!, Substitute.For<IPipelineGateway>(), orchestrator, Options.Create(new OrchestrationOptions()), Options.Create(new JobOptions()), new SystemClock());
        await handler.HandleAsync(ApprovalJob(ApprovalDecision.Approved, nameof(RemediationKind.CodePatch)), CancellationToken.None);
        await orchestrator.Received(1).OnApprovalAsync(Guid.Parse("11111111-1111-1111-1111-111111111111"), ApprovalDecision.Approved, Arg.Any<CancellationToken>());
    }

    [Theory]
    [Trait("Id", "PL-24")]
    [InlineData(1, 0)]
    [InlineData(3, 1)]
    public async Task ApprovalRecorded_PullRequestCannotBeOpened_OrchestratorToldOnTheLastTry(int attempt, int told)
    {
        var orchestrator = Substitute.For<IOrchestrator>();
        orchestrator.OnApprovalAsync(default, default, default).ReturnsForAnyArgs(Task.FromException(new HttpRequestException("GitHub said 422")));
        var handler = new ApprovalRecordedHandler(null!, Substitute.For<IPipelineGateway>(), orchestrator, Options.Create(new OrchestrationOptions()), Options.Create(new JobOptions { MaxAttempts = 3 }), new SystemClock());

        await Should.ThrowAsync<HttpRequestException>(() => handler.HandleAsync(ApprovalJob(ApprovalDecision.Approved, nameof(RemediationKind.CodePatch), attempt), CancellationToken.None));

        await orchestrator.Received(told).OnPipelineEventAsync(
            Arg.Is<PipelineEvent>(e => e.Workflow == PipelineWorkflows.PullRequest && e.Conclusion == PipelineConclusion.Failure), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ApprovalRecorded_LegacyPayloadWithoutKind_TreatedAsCodePatch()
    {
        var orchestrator = Substitute.For<IOrchestrator>();
        var handler = new ApprovalRecordedHandler(null!, Substitute.For<IPipelineGateway>(), orchestrator, Options.Create(new OrchestrationOptions()), Options.Create(new JobOptions()), new SystemClock());
        await handler.HandleAsync(ApprovalJob(ApprovalDecision.Rejected, null), CancellationToken.None);
        await orchestrator.Received(1).OnApprovalAsync(Arg.Any<Guid>(), ApprovalDecision.Rejected, Arg.Any<CancellationToken>());
    }

    [Fact]
    public void AddSentinelWorker_RegistersDatabaseBackedOrchestrationPorts()
    {
        var services = new ServiceCollection();
        services.AddSentinelWorker(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Sentinel:Adapters:Orchestrator"] = "Real",
        }).Build());

        services.Single(d => d.ServiceType == typeof(IIncidentLocator)).ImplementationType.ShouldBe(typeof(EfIncidentLocator));
        services.Single(d => d.ServiceType == typeof(IDeploymentCatalog)).ImplementationType.ShouldBe(typeof(EfDeploymentCatalog));
        services.Single(d => d.ServiceType == typeof(IOrchestrator)).ImplementationType.ShouldBe(typeof(IncidentOrchestrator));
    }

    [Fact]
    public void AddSentinelWorker_FakeOrchestrator_KeepsPlaceholder()
    {
        var services = new ServiceCollection();
        services.AddSentinelWorker(new ConfigurationBuilder().Build());
        services.Single(d => d.ServiceType == typeof(IOrchestrator)).ImplementationType.ShouldBe(typeof(PlaceholderOrchestrator));
    }
}
