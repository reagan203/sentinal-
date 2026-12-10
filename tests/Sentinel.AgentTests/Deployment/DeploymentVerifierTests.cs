using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Sentinel.AgentTests.Fakes;
using Sentinel.Application.Deployments;
using Sentinel.Contracts;
using Sentinel.Domain;

namespace Sentinel.AgentTests.Deployment;

[Trait("Category", "Agent")]
public sealed class DeploymentVerifierTests
{
    private static (DeploymentVerifier sut, ManualClock clock, ITelemetryQuery telemetry) Make(double errRate = 0.002, double poolPct = 12.0, double p95Ms = 180.0, double requests = 100.0)
    {
        var clock = new ManualClock();
        var telemetry = Substitute.For<ITelemetryQuery>();
        var now = clock.UtcNow;
        SetupMetrics(telemetry, errRate, poolPct, p95Ms, requests);
        return (new DeploymentVerifier(telemetry, clock, NullLogger<DeploymentVerifier>.Instance), clock, telemetry);
    }

    private static void SetupMetrics(ITelemetryQuery t, double errRate, double poolPct, double p95Ms, double requests)
    {
        t.GetMetricSeriesAsync(Arg.Any<string>(), MetricNames.ErrorRate, Arg.Any<DateTimeOffset>(), Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>())
            .Returns(c => Task.FromResult<IReadOnlyList<MetricPoint>>(new[] { new MetricPoint((DateTimeOffset)c[2], errRate, new Dictionary<string, string>()) }));
        t.GetMetricSeriesAsync(Arg.Any<string>(), MetricNames.PoolUsagePct, Arg.Any<DateTimeOffset>(), Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>())
            .Returns(c => Task.FromResult<IReadOnlyList<MetricPoint>>(new[] { new MetricPoint((DateTimeOffset)c[2], poolPct, new Dictionary<string, string>()) }));
        t.GetMetricSeriesAsync(Arg.Any<string>(), MetricNames.P95LatencyMs, Arg.Any<DateTimeOffset>(), Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>())
            .Returns(c => Task.FromResult<IReadOnlyList<MetricPoint>>(new[] { new MetricPoint((DateTimeOffset)c[2], p95Ms, new Dictionary<string, string>()) }));
        t.GetMetricSeriesAsync(Arg.Any<string>(), MetricNames.RequestCount, Arg.Any<DateTimeOffset>(), Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>())
            .Returns(c => Task.FromResult<IReadOnlyList<MetricPoint>>(new[] { new MetricPoint((DateTimeOffset)c[2], requests, new Dictionary<string, string>()) }));
    }

    [Fact]
    [Trait("Id", "AI-T90")]
    public async Task VerifyAsync_AllMetricsHealthy_ReturnsPassed()
    {
        var (sut, _, _) = Make(errRate: 0.002, poolPct: 12.0, p95Ms: 180.0, requests: 100.0);
        var result = await sut.VerifyAsync(Guid.NewGuid(), CancellationToken.None);
        result.Result.ShouldBe(VerificationResultKind.Passed);
    }

    [Fact]
    [Trait("Id", "AI-T91")]
    public async Task VerifyAsync_ErrorRateAboveThreshold_ReturnsFailed()
    {
        var (sut, _, _) = Make(errRate: 0.05, requests: 100.0);
        var result = await sut.VerifyAsync(Guid.NewGuid(), CancellationToken.None);
        result.Result.ShouldBe(VerificationResultKind.Failed);
        result.Reason.ShouldContain("Error rate");
    }

    [Fact]
    [Trait("Id", "AI-T92")]
    public async Task VerifyAsync_PoolUsageAboveThreshold_ReturnsFailed()
    {
        var (sut, _, _) = Make(poolPct: 85.0, requests: 100.0);
        var result = await sut.VerifyAsync(Guid.NewGuid(), CancellationToken.None);
        result.Result.ShouldBe(VerificationResultKind.Failed);
        result.Reason.ShouldContain("Pool usage");
    }

    [Fact]
    [Trait("Id", "AI-T93")]
    public async Task VerifyAsync_P95AboveThreshold_ReturnsFailed()
    {
        var (sut, _, _) = Make(p95Ms: 3000.0, requests: 100.0);
        var result = await sut.VerifyAsync(Guid.NewGuid(), CancellationToken.None);
        result.Result.ShouldBe(VerificationResultKind.Failed);
        result.Reason.ShouldContain("p95");
    }

    [Fact]
    [Trait("Id", "AI-T94")]
    public async Task VerifyAsync_InsufficientTraffic_ReturnsInconclusive()
    {
        var (sut, _, _) = Make(requests: 10.0);
        var result = await sut.VerifyAsync(Guid.NewGuid(), CancellationToken.None);
        result.Result.ShouldBe(VerificationResultKind.Inconclusive);
        result.Reason.ShouldContain("Insufficient traffic");
    }

    [Fact]
    [Trait("Id", "AI-T95")]
    public async Task VerifyAsync_TelemetryUnavailable_ReturnsInconclusive()
    {
        var clock = new ManualClock();
        var telemetry = Substitute.For<ITelemetryQuery>();
        telemetry.GetMetricSeriesAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<DateTimeOffset>(), Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>())
            .Returns<Task<IReadOnlyList<MetricPoint>>>(_ => throw new TelemetryUnavailableException("down"));
        var sut = new DeploymentVerifier(telemetry, clock, NullLogger<DeploymentVerifier>.Instance);
        var result = await sut.VerifyAsync(Guid.NewGuid(), CancellationToken.None);
        result.Result.ShouldBe(VerificationResultKind.Inconclusive);
        result.Reason.ShouldContain("Telemetry unavailable");
    }

    [Fact]
    [Trait("Id", "AI-T96")]
    public async Task VerifyAsync_PassedResult_IncludesBaselineAndPost()
    {
        var (sut, _, _) = Make(errRate: 0.002, requests: 100.0);
        var result = await sut.VerifyAsync(Guid.NewGuid(), CancellationToken.None);
        result.Baseline.ShouldNotBeEmpty();
        result.Post.ShouldNotBeEmpty();
    }

    [Fact]
    [Trait("Id", "AI-T97")]
    public async Task VerifyAsync_PassedResult_HasMeaningfulReason()
    {
        var (sut, _, _) = Make(errRate: 0.002, poolPct: 12.0, p95Ms: 180.0, requests: 100.0);
        var result = await sut.VerifyAsync(Guid.NewGuid(), CancellationToken.None);
        result.Reason.ShouldNotBeEmpty();
        result.Reason.ShouldContain("Recovery confirmed");
    }

    [Fact]
    [Trait("Id", "CT-13")]
    public async Task VerifyAsync_RepeatedCalls_ConsistentResults()
    {
        var (sut, _, _) = Make(errRate: 0.002, requests: 100.0);
        var id = Guid.NewGuid();
        var r1 = await sut.VerifyAsync(id, CancellationToken.None);
        var r2 = await sut.VerifyAsync(id, CancellationToken.None);
        r1.Result.ShouldBe(r2.Result);
    }

    [Fact]
    [Trait("Id", "AI-T99")]
    public async Task VerifyAsync_ExactlyAtErrThreshold_ReturnsPassed()
    {
        var (sut, _, _) = Make(errRate: 0.009, requests: 100.0);
        var result = await sut.VerifyAsync(Guid.NewGuid(), CancellationToken.None);
        result.Result.ShouldBe(VerificationResultKind.Passed);
    }
}
