using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Sentinel.AgentTests.Fakes;
using Sentinel.Application.Deployments;
using Sentinel.Application.Orchestration;
using Sentinel.Contracts;
using Sentinel.Domain;

namespace Sentinel.AgentTests.Deployment;

[Trait("Category", "Agent")]
public sealed class DeploymentVerifierTests
{
    private sealed record Rig(DeploymentVerifier Sut, ManualClock Clock, ITelemetryQuery Telemetry, DeploymentFacts Dep);

    private static Rig Make(double errRate = 0.002, double poolPct = 12.0, double p95Ms = 180.0, double requests = 100.0, bool ready = true, string environment = "staging")
    {
        var clock = new ManualClock();
        var telemetry = Substitute.For<ITelemetryQuery>();
        var catalog = Substitute.For<IDeploymentCatalog>();
        var dep = new DeploymentFacts(Guid.NewGuid(), Guid.NewGuid(), "payments-api", environment, "1.4.3", DeploymentType.Fix, clock.UtcNow);
        catalog.GetAsync(dep.Id, Arg.Any<CancellationToken>()).Returns(dep);
        Setup(telemetry, MetricNames.ErrorRate, errRate);
        Setup(telemetry, MetricNames.PoolUsagePct, poolPct);
        Setup(telemetry, MetricNames.P95LatencyMs, p95Ms);
        Setup(telemetry, MetricNames.RequestCount, requests);
        if (ready) clock.Advance(DeploymentVerifier.depReadyAfter);
        return new Rig(new DeploymentVerifier(telemetry, catalog, clock, NullLogger<DeploymentVerifier>.Instance), clock, telemetry, dep);
    }

    private static void Setup(ITelemetryQuery t, string metric, double? value) =>
        t.GetMetricSeriesAsync(Arg.Any<string>(), metric, Arg.Any<DateTimeOffset>(), Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>())
            .Returns(c => Task.FromResult<IReadOnlyList<MetricPoint>>(value is null ? [] : [new MetricPoint((DateTimeOffset)c[2], value.Value, new Dictionary<string, string>())]));

    private static Task<VerificationResult> Verify(Rig r) => r.Sut.VerifyAsync(r.Dep.Id, CancellationToken.None);

    [Fact]
    [Trait("Id", "AI-T110")]
    public async Task Healthy_Passes() => (await Verify(Make())).Result.ShouldBe(VerificationResultKind.Passed);

    [Theory]
    [Trait("Id", "AI-T111")]
    [InlineData(0.05, 12.0, 180.0, "error rate")]
    [InlineData(0.002, 85.0, 180.0, "pool usage")]
    [InlineData(0.002, 12.0, 3000.0, "p95")]
    public async Task OverThreshold_Fails(double err, double pool, double p95, string reason)
    {
        var r = await Verify(Make(err, pool, p95));
        r.Result.ShouldBe(VerificationResultKind.Failed);
        r.Reason.ShouldContain(reason);
    }

    [Theory]
    [Trait("Id", "AI-T112")]
    [InlineData(0.01, 70.0, 2000.0)]
    [InlineData(0.0, 0.0, 0.0)]
    public async Task AtThreshold_Passes(double err, double pool, double p95) =>
        (await Verify(Make(err, pool, p95))).Result.ShouldBe(VerificationResultKind.Passed);

    [Fact]
    [Trait("Id", "AI-T113")]
    public async Task LowTraffic_IsInconclusive()
    {
        var r = await Verify(Make(requests: 10));
        r.Result.ShouldBe(VerificationResultKind.Inconclusive);
        r.Reason.ShouldContain("Insufficient traffic");
    }

    [Theory]
    [Trait("Id", "AI-T114")]
    [InlineData(MetricNames.ErrorRate)]
    [InlineData(MetricNames.PoolUsagePct)]
    [InlineData(MetricNames.P95LatencyMs)]
    [InlineData(MetricNames.RequestCount)]
    public async Task MissingMetric_IsInconclusive_NeverPasses(string metric)
    {
        var rig = Make();
        Setup(rig.Telemetry, metric, null);
        (await Verify(rig)).Result.ShouldBe(VerificationResultKind.Inconclusive);
    }

    [Fact]
    [Trait("Id", "AI-T115")]
    public async Task TelemetryUnavailable_IsInconclusive()
    {
        var rig = Make();
        rig.Telemetry.GetMetricSeriesAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<DateTimeOffset>(), Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>())
            .Returns<Task<IReadOnlyList<MetricPoint>>>(_ => throw new TelemetryUnavailableException("down"));
        var r = await Verify(rig);
        r.Result.ShouldBe(VerificationResultKind.Inconclusive);
        r.Reason.ShouldContain("Telemetry unavailable");
    }

    [Fact]
    [Trait("Id", "CT-13")]
    public async Task BeforeWindowCloses_IsPending_ThenDecides()
    {
        var rig = Make(ready: false);
        (await Verify(rig)).Result.ShouldBe(VerificationResultKind.Pending);
        await rig.Telemetry.DidNotReceiveWithAnyArgs().GetMetricSeriesAsync(default!, default!, default, default, default);

        rig.Clock.Advance(DeploymentVerifier.depReadyAfter);
        var r1 = await Verify(rig);
        var r2 = await Verify(rig);
        r1.Result.ShouldBe(VerificationResultKind.Passed);
        r2.Result.ShouldBe(r1.Result);
    }

    [Fact]
    [Trait("Id", "AI-T116")]
    public async Task Windows_AreAnchoredOnDeployedAt_AndUseDeploymentService()
    {
        var rig = Make();
        rig.Clock.Advance(TimeSpan.FromHours(3));
        await Verify(rig);

        var at = rig.Dep.DeployedAt;
        await rig.Telemetry.Received().GetMetricSeriesAsync("payments-api", MetricNames.ErrorRate, at - DeploymentVerifier.depWindow, at, Arg.Any<CancellationToken>());
        await rig.Telemetry.Received().GetMetricSeriesAsync("payments-api", MetricNames.ErrorRate, at + DeploymentVerifier.depWarmUp,
            at + DeploymentVerifier.depWarmUp + DeploymentVerifier.depWindow, Arg.Any<CancellationToken>());
    }

    [Fact]
    [Trait("Id", "AI-T117")]
    public async Task UnknownDeployment_Throws()
    {
        var rig = Make();
        await Should.ThrowAsync<NotFoundException>(() => rig.Sut.VerifyAsync(Guid.NewGuid(), CancellationToken.None));
    }

    [Fact]
    [Trait("Id", "AI-T118")]
    public async Task Result_CarriesBaselineAndPost_AndInvariantReason()
    {
        var prev = System.Globalization.CultureInfo.CurrentCulture;
        System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("de-DE");
        try
        {
            var r = await Verify(Make(p95Ms: 2500.5));
            r.Baseline.ShouldNotBeEmpty();
            r.Post.ShouldNotBeEmpty();
            r.Reason.ShouldContain("2500");
            r.Reason.ShouldNotContain("2.500");
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = prev;
        }
    }
    private static VerificationResult Minute(VerificationResultKind kind) =>
        new(kind, new Dictionary<string, double>(), new Dictionary<string, double>(), kind.ToString());

    [Fact]
    [Trait("Id", "AI-T42")]
    public void Streak_ThreeHealthyMinutes_Passes_SpikeResets_ShortIsPending()
    {
        var baseline = new Dictionary<string, double>();
        DeploymentVerifier.StreakVerdict([Minute(VerificationResultKind.Passed), Minute(VerificationResultKind.Passed), Minute(VerificationResultKind.Passed)], 3, baseline)
            .Result.ShouldBe(VerificationResultKind.Passed);
        var reset = DeploymentVerifier.StreakVerdict([Minute(VerificationResultKind.Passed), Minute(VerificationResultKind.Failed), Minute(VerificationResultKind.Passed)], 3, baseline);
        reset.Result.ShouldBe(VerificationResultKind.Inconclusive);
        reset.Reason.ShouldContain("reset at 1 of 3");
        DeploymentVerifier.StreakVerdict([Minute(VerificationResultKind.Passed)], 3, baseline).Result.ShouldBe(VerificationResultKind.Pending);
        DeploymentVerifier.StreakVerdict([], 3, baseline).Result.ShouldBe(VerificationResultKind.Pending);
    }

    [Fact]
    [Trait("Id", "AI-T43")]
    public async Task Production_NeedsThreeHealthyMinutesAfterWarmUp()
    {
        var r = Make(environment: "production");
        (await Verify(r)).Result.ShouldBe(VerificationResultKind.Pending);
        r.Clock.Advance(TimeSpan.FromMinutes(2));
        var verdict = await Verify(r);
        verdict.Result.ShouldBe(VerificationResultKind.Passed);
        verdict.Reason.ShouldContain("3 consecutive healthy minutes");
    }

    [Fact]
    [Trait("Id", "AI-T44")]
    public async Task Production_Spiking_IsInconclusiveNotPassed()
    {
        var r = Make(errRate: 0.3, environment: "production");
        r.Clock.Advance(TimeSpan.FromMinutes(2));
        (await Verify(r)).Result.ShouldBe(VerificationResultKind.Inconclusive);
    }

    [Theory]
    [Trait("Id", "AI-T45")]
    [InlineData(VerificationResultKind.Passed, 60, GuardDecision.Healthy)]
    [InlineData(VerificationResultKind.Failed, 60, GuardDecision.ProposeRollback)]
    [InlineData(VerificationResultKind.Pending, 60, GuardDecision.KeepWatching)]
    [InlineData(VerificationResultKind.Inconclusive, 599, GuardDecision.KeepWatching)]
    [InlineData(VerificationResultKind.Inconclusive, 600, GuardDecision.ProposeRollback)]
    public void Guard_Decides(VerificationResultKind kind, int secondsAfterDeploy, GuardDecision expected)
    {
        var deployedAt = new DateTimeOffset(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);
        DeploymentGuard.Decide(kind, deployedAt.AddSeconds(secondsAfterDeploy), deployedAt, TimeSpan.FromMinutes(10)).ShouldBe(expected);
    }
}
