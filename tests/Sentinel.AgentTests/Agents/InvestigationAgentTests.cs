using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Sentinel.AgentTests.Fakes;
using Sentinel.Agents.Investigation;
using Sentinel.Contracts;
using Sentinel.Domain;

namespace Sentinel.AgentTests.Agents;

[Trait("Category", "Agent")]
public sealed class InvestigationAgentTests
{
    private static string SuccessJson() => JsonSerializer.Serialize(new
    {
        succeeded = true,
        summary = "DB pool exhaustion causing 5xx errors",
        evidence_summary = new[] { "error_rate: 0.47", "pool_usage_pct: 98%" },
        next_actions = new[] { "diagnose" },
    });

    private static (InvestigationAgent agent, ITelemetryQuery telemetry) Make(string responseJson)
    {
        var llm = Substitute.For<ILlmProvider>();
        llm.CompleteAsync(Arg.Any<LlmRequest>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new LlmResponse("m", responseJson, 10, 20)));
        var telemetry = Substitute.For<ITelemetryQuery>();
        SetupNormalTelemetry(telemetry);
        return (new InvestigationAgent(llm, new ManualClock(), telemetry, NullLogger<InvestigationAgent>.Instance), telemetry);
    }

    private static void SetupNormalTelemetry(ITelemetryQuery t)
    {
        var now = DateTimeOffset.UtcNow;
        var point = new MetricPoint(now, 0.47, new Dictionary<string, string>());
        t.GetMetricSeriesAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<DateTimeOffset>(), Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<MetricPoint>>(new[] { point }));
        t.SearchLogsAsync(Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<DateTimeOffset>(), Arg.Any<DateTimeOffset>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<LogRecord>>(Array.Empty<LogRecord>()));
        t.GetSlowTracesAsync(Arg.Any<string>(), Arg.Any<DateTimeOffset>(), Arg.Any<DateTimeOffset>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<TraceSummary>>(Array.Empty<TraceSummary>()));
    }

    [Fact]
    [Trait("Id", "AI-T60")]
    public async Task ExecuteAsync_CollectsMetricEvidence()
    {
        var (agent, _) = Make(SuccessJson());
        var result = await agent.ExecuteAsync(IncidentFactory.MakeCtx(), CancellationToken.None);
        result.NewEvidence.ShouldContain(e => e.Source == "prometheus");
    }

    [Fact]
    [Trait("Id", "AI-T61")]
    public async Task ExecuteAsync_AllMetricNamesQueried()
    {
        var (agent, telemetry) = Make(SuccessJson());
        await agent.ExecuteAsync(IncidentFactory.MakeCtx(), CancellationToken.None);
        await telemetry.Received().GetMetricSeriesAsync("payments-api", MetricNames.ErrorRate, Arg.Any<DateTimeOffset>(), Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>());
        await telemetry.Received().GetMetricSeriesAsync("payments-api", MetricNames.P95LatencyMs, Arg.Any<DateTimeOffset>(), Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>());
        await telemetry.Received().GetMetricSeriesAsync("payments-api", MetricNames.PoolUsagePct, Arg.Any<DateTimeOffset>(), Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>());
        await telemetry.Received().GetMetricSeriesAsync("payments-api", MetricNames.RequestRate, Arg.Any<DateTimeOffset>(), Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    [Trait("Id", "AI-T62")]
    public async Task ExecuteAsync_LogsQueried()
    {
        var (agent, telemetry) = Make(SuccessJson());
        await agent.ExecuteAsync(IncidentFactory.MakeCtx(), CancellationToken.None);
        await telemetry.Received().SearchLogsAsync(Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<DateTimeOffset>(), Arg.Any<DateTimeOffset>(), Arg.Any<int>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    [Trait("Id", "AI-T63")]
    public async Task ExecuteAsync_TracesQueried()
    {
        var (agent, telemetry) = Make(SuccessJson());
        await agent.ExecuteAsync(IncidentFactory.MakeCtx(), CancellationToken.None);
        await telemetry.Received().GetSlowTracesAsync(Arg.Any<string>(), Arg.Any<DateTimeOffset>(), Arg.Any<DateTimeOffset>(), Arg.Any<int>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    [Trait("Id", "AI-T64")]
    public async Task ExecuteAsync_TelemetryUnavailable_StillSucceeds_WhenLlmSucceeds()
    {
        var llm = Substitute.For<ILlmProvider>();
        llm.CompleteAsync(Arg.Any<LlmRequest>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new LlmResponse("m", SuccessJson(), 1, 1)));
        var telemetry = Substitute.For<ITelemetryQuery>();
        telemetry.GetMetricSeriesAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<DateTimeOffset>(), Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>())
            .Returns<Task<IReadOnlyList<MetricPoint>>>(_ => throw new TelemetryUnavailableException("down"));
        telemetry.SearchLogsAsync(Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<DateTimeOffset>(), Arg.Any<DateTimeOffset>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns<Task<IReadOnlyList<LogRecord>>>(_ => throw new TelemetryUnavailableException("down"));
        telemetry.GetSlowTracesAsync(Arg.Any<string>(), Arg.Any<DateTimeOffset>(), Arg.Any<DateTimeOffset>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns<Task<IReadOnlyList<TraceSummary>>>(_ => throw new TelemetryUnavailableException("down"));
        var agent = new InvestigationAgent(llm, new ManualClock(), telemetry, NullLogger<InvestigationAgent>.Instance);
        var result = await agent.ExecuteAsync(IncidentFactory.MakeCtx(), CancellationToken.None);
        result.Succeeded.ShouldBeTrue();
    }

    [Fact]
    [Trait("Id", "AI-T65")]
    public async Task ExecuteAsync_TrafficAbsentDetected_WhenAllPointsAbsent()
    {
        var llm = Substitute.For<ILlmProvider>();
        llm.CompleteAsync(Arg.Any<LlmRequest>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new LlmResponse("m", SuccessJson(), 1, 1)));
        var telemetry = Substitute.For<ITelemetryQuery>();
        var now = DateTimeOffset.UtcNow;
        var present = new MetricPoint(now, 0.47, new Dictionary<string, string>());
        var absentPoint = new MetricPoint(now, 1.0, new Dictionary<string, string>());
        telemetry.GetMetricSeriesAsync(Arg.Any<string>(), Arg.Is<string>(m => m != MetricNames.TrafficAbsent), Arg.Any<DateTimeOffset>(), Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<MetricPoint>>(new[] { present }));
        telemetry.GetMetricSeriesAsync(Arg.Any<string>(), MetricNames.TrafficAbsent, Arg.Any<DateTimeOffset>(), Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<MetricPoint>>(new[] { absentPoint }));
        telemetry.SearchLogsAsync(Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<DateTimeOffset>(), Arg.Any<DateTimeOffset>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<LogRecord>>(Array.Empty<LogRecord>()));
        telemetry.GetSlowTracesAsync(Arg.Any<string>(), Arg.Any<DateTimeOffset>(), Arg.Any<DateTimeOffset>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<TraceSummary>>(Array.Empty<TraceSummary>()));
        var agent = new InvestigationAgent(llm, new ManualClock(), telemetry, NullLogger<InvestigationAgent>.Instance);
        var result = await agent.ExecuteAsync(IncidentFactory.MakeCtx(), CancellationToken.None);
        result.NewEvidence.ShouldContain(e => e.ToolCallId == "metric:traffic_absent");
    }

    [Fact]
    [Trait("Id", "AI-T66")]
    public async Task ExecuteAsync_AgentNameIsCorrect()
    {
        var (agent, _) = Make(SuccessJson());
        var result = await agent.ExecuteAsync(IncidentFactory.MakeCtx(), CancellationToken.None);
        result.AgentName.ShouldBe("InvestigationAgent");
    }

    [Fact]
    [Trait("Id", "AI-T67")]
    public async Task ExecuteAsync_PoolLogs_ProducePoolEvidence()
    {
        var llm = Substitute.For<ILlmProvider>();
        llm.CompleteAsync(Arg.Any<LlmRequest>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new LlmResponse("m", SuccessJson(), 1, 1)));
        var telemetry = Substitute.For<ITelemetryQuery>();
        var now = DateTimeOffset.UtcNow;
        var pt = new MetricPoint(now, 0.1, new Dictionary<string, string>());
        telemetry.GetMetricSeriesAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<DateTimeOffset>(), Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<MetricPoint>>(new[] { pt }));
        var poolLog = new LogRecord(now, "payments-api", "prod", "Error",
            "The connection pool has been exhausted, either raise Max Pool Size (currently 100)", null, null,
            new Dictionary<string, string>());
        telemetry.SearchLogsAsync(Arg.Any<string>(), Arg.Is<string?>(t => t == null), Arg.Any<DateTimeOffset>(), Arg.Any<DateTimeOffset>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<LogRecord>>(new[] { poolLog }));
        telemetry.SearchLogsAsync(Arg.Any<string>(), Arg.Is<string?>(t => t == "connection pool"), Arg.Any<DateTimeOffset>(), Arg.Any<DateTimeOffset>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<LogRecord>>(new[] { poolLog }));
        telemetry.GetSlowTracesAsync(Arg.Any<string>(), Arg.Any<DateTimeOffset>(), Arg.Any<DateTimeOffset>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<TraceSummary>>(Array.Empty<TraceSummary>()));
        var agent = new InvestigationAgent(llm, new ManualClock(), telemetry, NullLogger<InvestigationAgent>.Instance);
        var result = await agent.ExecuteAsync(IncidentFactory.MakeCtx(), CancellationToken.None);
        result.NewEvidence.ShouldContain(e => e.ToolCallId == "logs:pool");
    }
}
