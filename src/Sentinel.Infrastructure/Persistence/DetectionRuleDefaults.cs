using Sentinel.Domain;
using Sentinel.Domain.Entities;

namespace Sentinel.Infrastructure.Persistence;

/// <summary>The FR-05 rules every monitored service starts with: the seeded demo service and any registered later.</summary>
public static class DetectionRuleDefaults
{
    public static IReadOnlyList<DetectionRule> For(Guid serviceId) =>
    [
        Rule(serviceId, DetectionRuleKind.ErrorRate, 0.10, 100),
        Rule(serviceId, DetectionRuleKind.LatencyP95, 2000, 0),
        Rule(serviceId, DetectionRuleKind.PoolUsage, 0.90, 0),
    ];

    private static DetectionRule Rule(Guid serviceId, DetectionRuleKind kind, double threshold, int minRequests) =>
        new() { Id = Guid.NewGuid(), ServiceId = serviceId, Kind = kind, Threshold = threshold, MinRequests = minRequests, Windows = 2, Enabled = true };
}
