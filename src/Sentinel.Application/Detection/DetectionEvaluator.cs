using Sentinel.Contracts;
using Sentinel.Domain;
using Sentinel.Domain.Entities;

namespace Sentinel.Application.Detection;

public sealed record DetectionBreach(DetectionRuleKind Kind, double Value, double Threshold, string Title);

public static class DetectionEvaluator
{
    public static readonly TimeSpan durWindow = TimeSpan.FromMinutes(1);
    public static readonly TimeSpan durDedup = TimeSpan.FromMinutes(15);

    public static string MetricFor(DetectionRuleKind detKind) => detKind switch
    {
        DetectionRuleKind.ErrorRate => MetricNames.ErrorRate,
        DetectionRuleKind.LatencyP95 => MetricNames.P95LatencyMs,
        DetectionRuleKind.PoolUsage => MetricNames.PoolUsagePct,
        _ => throw new ArgumentOutOfRangeException(nameof(detKind), detKind, null),
    };

    public static string FingerprintPrefix(string svcName) => $"{svcName}:detect:";

    public static string Fingerprint(string svcName, DetectionRuleKind detKind) => $"{FingerprintPrefix(svcName)}{detKind}";

    public static DetectionBreach? Evaluate(
        DetectionRule detRule, string svcName, IReadOnlyList<MetricPoint> metValues, IReadOnlyList<MetricPoint> metCounts, DateTimeOffset tsNow)
    {
        var detWindows = Math.Max(1, detRule.Windows);
        double? detLast = null;
        for (var detIndex = 0; detIndex < detWindows; detIndex++)
        {
            var tsTo = tsNow - (durWindow * detIndex);
            var tsFrom = tsTo - durWindow;
            var metInWindow = metValues.Where(p => p.Timestamp > tsFrom && p.Timestamp <= tsTo && double.IsFinite(p.Value)).ToList();
            if (metInWindow.Count == 0) return null;

            var metValue = Normalize(detRule, metInWindow.Average(p => p.Value));
            if (metValue <= detRule.Threshold) return null;

            if (detRule.MinRequests > 0)
            {
                var metRequests = metCounts.Where(p => p.Timestamp > tsFrom && p.Timestamp <= tsTo && double.IsFinite(p.Value)).Sum(p => p.Value);
                if (metRequests < detRule.MinRequests) return null;
            }

            detLast ??= metValue;
        }

        return new DetectionBreach(detRule.Kind, detLast!.Value, detRule.Threshold, Title(detRule.Kind, svcName, detLast.Value, detRule.Threshold));
    }

    private static double Normalize(DetectionRule detRule, double metValue) =>
        detRule.Kind == DetectionRuleKind.PoolUsage && detRule.Threshold <= 1 ? metValue / 100 : metValue;

    private static string Title(DetectionRuleKind detKind, string svcName, double metValue, double detThreshold) => detKind switch
    {
        DetectionRuleKind.ErrorRate => $"{svcName}: error rate {metValue:P0} above {detThreshold:P0}",
        DetectionRuleKind.LatencyP95 => $"{svcName}: p95 latency {metValue:0} ms above {detThreshold:0} ms",
        _ => $"{svcName}: connection pool usage {metValue:P0} above {detThreshold:P0}",
    };
}
