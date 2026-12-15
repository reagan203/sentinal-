using Sentinel.Application.Detection;
using Sentinel.Contracts;
using Sentinel.Domain;
using Sentinel.Domain.Entities;

namespace Sentinel.AgentTests.Detection;

[Trait("Category", "Agent")]
public sealed class DetectionEvaluatorTests
{
    private static readonly DateTimeOffset tsNow = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);

    private static DetectionRule Rule(DetectionRuleKind detKind, double detThreshold, int detMinRequests = 0) =>
        new() { Id = Guid.NewGuid(), ServiceId = Guid.NewGuid(), Kind = detKind, Threshold = detThreshold, MinRequests = detMinRequests, Windows = 2 };

    private static List<MetricPoint> Series(params double[] metValuesOldestFirst) =>
        metValuesOldestFirst.Select((v, i) => new MetricPoint(tsNow - TimeSpan.FromSeconds(30 + (60 * (metValuesOldestFirst.Length - 1 - i))), v, new Dictionary<string, string>())).ToList();

    [Fact]
    [Trait("Id", "AI-T15")]
    public void ErrorRate_TwoBreachingWindowsWithEnoughTraffic_Breaches()
    {
        var detBreach = DetectionEvaluator.Evaluate(Rule(DetectionRuleKind.ErrorRate, 0.10, 100), "payments-api", Series(0.4, 0.47), Series(120, 130), tsNow);
        detBreach.ShouldNotBeNull();
        detBreach.Value.ShouldBe(0.47);
        detBreach.Title.ShouldContain("error rate");
    }

    [Fact]
    [Trait("Id", "AI-T16")]
    public void ErrorRate_OnlyLatestWindowBreaches_DoesNotBreach() =>
        DetectionEvaluator.Evaluate(Rule(DetectionRuleKind.ErrorRate, 0.10, 100), "svc", Series(0.05, 0.47), Series(120, 130), tsNow).ShouldBeNull();

    [Fact]
    [Trait("Id", "AI-T17")]
    public void ErrorRate_TooFewRequests_DoesNotBreach() =>
        DetectionEvaluator.Evaluate(Rule(DetectionRuleKind.ErrorRate, 0.10, 100), "svc", Series(0.9, 0.9), Series(20, 30), tsNow).ShouldBeNull();

    [Fact]
    [Trait("Id", "AI-T18")]
    public void Latency_AboveTwoSecondsBothWindows_Breaches() =>
        DetectionEvaluator.Evaluate(Rule(DetectionRuleKind.LatencyP95, 2000), "svc", Series(2500, 3100), [], tsNow).ShouldNotBeNull();

    [Fact]
    [Trait("Id", "AI-T19")]
    public void Pool_PercentMetricAgainstRatioThreshold_Normalized()
    {
        DetectionEvaluator.Evaluate(Rule(DetectionRuleKind.PoolUsage, 0.90), "svc", Series(95, 98), [], tsNow).ShouldNotBeNull();
        DetectionEvaluator.Evaluate(Rule(DetectionRuleKind.PoolUsage, 0.90), "svc", Series(60, 70), [], tsNow).ShouldBeNull();
    }

    [Fact]
    [Trait("Id", "AI-T20")]
    public void MissingWindowOrNaN_DoesNotBreach()
    {
        DetectionEvaluator.Evaluate(Rule(DetectionRuleKind.LatencyP95, 2000), "svc", Series(3000), [], tsNow).ShouldBeNull();
        DetectionEvaluator.Evaluate(Rule(DetectionRuleKind.LatencyP95, 2000), "svc", Series(double.NaN, 3000), [], tsNow).ShouldBeNull();
    }

    [Fact]
    [Trait("Id", "AI-T21")]
    public void Fingerprint_StablePerServiceAndKind() =>
        DetectionEvaluator.Fingerprint("payments-api", DetectionRuleKind.ErrorRate).ShouldBe("payments-api:detect:ErrorRate");
}
