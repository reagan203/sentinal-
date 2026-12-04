using System.Collections.Concurrent;
using Sentinel.Contracts;
using Sentinel.Domain;

namespace Sentinel.Infrastructure.Fakes;

/// <summary>
/// Fake IDeploymentVerifier (Dev 2 owns the real one, AI-12). Pending until the post-deploy window (60 s, deep-end S8)
/// has elapsed on the IClock, then the configured verdict (Passed by default).
/// </summary>
public sealed class ConfigurableVerifier(IClock clock) : IDeploymentVerifier
{
    private readonly ConcurrentDictionary<Guid, DateTimeOffset> _deployments = new();

    public TimeSpan Window { get; set; } = TimeSpan.FromSeconds(60);

    public VerificationResultKind Verdict { get; set; } = VerificationResultKind.Passed;

    public void RegisterDeployment(Guid deploymentId, DateTimeOffset deployedAt) => _deployments[deploymentId] = deployedAt;

    public Task<VerificationResult> VerifyAsync(Guid deploymentId, CancellationToken ct)
    {
        if (!_deployments.TryGetValue(deploymentId, out var deployedAt))
        {
            throw new NotFoundException("Deployment", deploymentId);
        }

        var baseline = new Dictionary<string, double> { ["errorRate"] = 0.428, ["p95Ms"] = 3120, ["poolPct"] = 100 };
        if (clock.UtcNow < deployedAt + Window)
        {
            return Task.FromResult(new VerificationResult(VerificationResultKind.Pending, baseline, new Dictionary<string, double>(),
                $"[simulated] waiting for the {Window.TotalSeconds:0} s post-deploy window"));
        }

        var post = new Dictionary<string, double> { ["errorRate"] = 0.004, ["p95Ms"] = 180, ["poolPct"] = 22 };
        return Task.FromResult(new VerificationResult(Verdict, baseline, post, $"[simulated] verdict {Verdict}"));
    }
}
