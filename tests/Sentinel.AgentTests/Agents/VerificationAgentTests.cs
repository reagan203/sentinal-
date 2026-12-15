using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Sentinel.AgentTests.Fakes;
using Sentinel.Agents.Verification;
using Sentinel.Contracts;
using Sentinel.Domain;

namespace Sentinel.AgentTests.Agents;

[Trait("Category", "Agent")]
public sealed class VerificationAgentTests
{
    private static (VerificationAgent agent, ITelemetryQuery telemetry) Make(string responseJson)
    {
        var llm = Substitute.For<ILlmProvider>();
        llm.CompleteAsync(Arg.Any<LlmRequest>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new LlmResponse("m", responseJson, 10, 20)));
        var telemetry = Substitute.For<ITelemetryQuery>();
        SetupNormalMetrics(telemetry);
        return (new VerificationAgent(llm, new ManualClock(), telemetry, NullLogger<VerificationAgent>.Instance), telemetry);
    }

    private static void SetupNormalMetrics(ITelemetryQuery telemetry)
    {
        var now = DateTimeOffset.UtcNow;
        var point = new MetricPoint(now, 0.002, new Dictionary<string, string>());
        telemetry.GetMetricSeriesAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<DateTimeOffset>(), Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<MetricPoint>>(new List<MetricPoint> { point }));
    }

    private static string PassedJson() => JsonSerializer.Serialize(new
    {
        succeeded = true,
        summary = "Recovery confirmed: error_rate 0.003, pool 12%, p95 180ms",
        verdict = "Passed",
        next_actions = new[] { "resolve" },
    });

    private static string FailedJson() => JsonSerializer.Serialize(new
    {
        succeeded = true,
        summary = "Still elevated error rate",
        verdict = "Failed",
        next_actions = new[] { "rollback" },
    });

    [Fact]
    [Trait("Id", "AI-T50")]
    public async Task ExecuteAsync_Recovery_Succeeds()
    {
        var (agent, _) = Make(PassedJson());
        var result = await agent.ExecuteAsync(IncidentFactory.MakeCtx(), CancellationToken.None);
        result.Succeeded.ShouldBeTrue();
        result.Summary.ShouldContain("Recovery confirmed");
    }

    [Fact]
    [Trait("Id", "AI-T51")]
    public async Task ExecuteAsync_CollectsPostDeployMetrics()
    {
        var (agent, telemetry) = Make(PassedJson());
        var result = await agent.ExecuteAsync(IncidentFactory.MakeCtx(), CancellationToken.None);
        result.NewEvidence.Count.ShouldBeGreaterThan(0);
        result.NewEvidence.ShouldContain(e => e.Source == "prometheus");
    }

    [Fact]
    [Trait("Id", "AI-T52")]
    public async Task ExecuteAsync_TelemetryUnavailable_StillCompletesWithLlmJudgment()
    {
        var llm = Substitute.For<ILlmProvider>();
        llm.CompleteAsync(Arg.Any<LlmRequest>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new LlmResponse("m", PassedJson(), 1, 1)));
        var telemetry = Substitute.For<ITelemetryQuery>();
        telemetry.GetMetricSeriesAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<DateTimeOffset>(), Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>())
            .Returns<Task<IReadOnlyList<MetricPoint>>>(_ => throw new TelemetryUnavailableException("down"));
        var agent = new VerificationAgent(llm, new ManualClock(), telemetry, NullLogger<VerificationAgent>.Instance);
        var result = await agent.ExecuteAsync(IncidentFactory.MakeCtx(), CancellationToken.None);
        result.NewEvidence.Count.ShouldBe(0);
    }

    [Fact]
    [Trait("Id", "AI-T53")]
    public async Task ExecuteAsync_AgentNameIsCorrect()
    {
        var (agent, _) = Make(PassedJson());
        var result = await agent.ExecuteAsync(IncidentFactory.MakeCtx(), CancellationToken.None);
        result.AgentName.ShouldBe("VerificationAgent");
    }

    [Fact]
    [Trait("Id", "AI-T54")]
    public async Task ExecuteAsync_FailedVerdict_ReturnsSucceededTrueWithNextActionRollback()
    {
        var (agent, _) = Make(FailedJson());
        var result = await agent.ExecuteAsync(IncidentFactory.MakeCtx(), CancellationToken.None);
        result.Succeeded.ShouldBeTrue();
        result.NextActions.ShouldContain("rollback");
    }

    [Fact]
    [Trait("Id", "AI-T55")]
    public async Task ExecuteAsync_LlmFails_ReturnsFailed()
    {
        var llm = Substitute.For<ILlmProvider>();
        llm.CompleteAsync(Arg.Any<LlmRequest>(), Arg.Any<CancellationToken>())
            .Returns<Task<LlmResponse>>(_ => throw new Exception("down"));
        var telemetry = Substitute.For<ITelemetryQuery>();
        SetupNormalMetrics(telemetry);
        var agent = new VerificationAgent(llm, new ManualClock(), telemetry, NullLogger<VerificationAgent>.Instance);
        var result = await agent.ExecuteAsync(IncidentFactory.MakeCtx(), CancellationToken.None);
        result.Succeeded.ShouldBeFalse();
    }

    [Fact]
    [Trait("Id", "AI-T56")]
    public async Task ExecuteAsync_PromptDoesNotContainBaselinePlaceholder()
    {
        string? capturedPrompt = null;
        var llm = Substitute.For<ILlmProvider>();
        llm.CompleteAsync(Arg.Any<LlmRequest>(), Arg.Any<CancellationToken>())
            .Returns(c =>
            {
                capturedPrompt = ((LlmRequest)c[0]).Prompt;
                return Task.FromResult(new LlmResponse("m", PassedJson(), 1, 1));
            });
        var telemetry = Substitute.For<ITelemetryQuery>();
        SetupNormalMetrics(telemetry);
        var agent = new VerificationAgent(llm, new ManualClock(), telemetry, NullLogger<VerificationAgent>.Instance);
        await agent.ExecuteAsync(IncidentFactory.MakeCtx(), CancellationToken.None);
        capturedPrompt!.ShouldNotContain("{{BASELINE}}");
    }
}
