using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Sentinel.Contracts;
using Sentinel.Domain;
using Sentinel.Infrastructure.Persistence;

namespace Sentinel.Infrastructure.Deployments;

/// <summary>
/// The Fake IDeploymentVerifier for running hosts (Sentinel:Adapters:Verifier = Fake), for when there is no deployed service to measure.
/// Reads the deployment from the database: Pending for Sentinel:FakeVerifier:PendingSeconds after it was reported, then
/// Sentinel:FakeVerifier:Result with simulated numbers that match the verdict. Reasons start with "[simulated]".
/// </summary>
public sealed class SimulatedDeploymentVerifier(
    IDbContextFactory<SentinelDbContext> contexts,
    IClock clock,
    IOptionsMonitor<FakeVerifierOptions> options) : IDeploymentVerifier
{
    private static readonly Dictionary<string, double> Baseline = new() { ["errorRate"] = 0.004, ["p95Ms"] = 180, ["poolPct"] = 22, ["requests"] = 600 };

    public async Task<VerificationResult> VerifyAsync(Guid deploymentId, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var deployedAt = await db.Deployments.AsNoTracking().Where(d => d.Id == deploymentId)
            .Select(d => (DateTimeOffset?)(d.FinishedAt ?? d.StartedAt)).FirstOrDefaultAsync(ct)
            ?? throw new NotFoundException("Deployment", deploymentId);

        var o = options.CurrentValue;
        var window = TimeSpan.FromSeconds(o.PendingSeconds);
        var left = deployedAt + window - clock.UtcNow;
        if (left > TimeSpan.Zero)
        {
            return new VerificationResult(VerificationResultKind.Pending, Baseline, new Dictionary<string, double>(),
                $"[simulated] post-deploy window: {Math.Ceiling(left.TotalSeconds):0} s left of {window.TotalSeconds:0} s");
        }

        return o.Result switch
        {
            VerificationResultKind.Failed => new VerificationResult(VerificationResultKind.Failed, Baseline,
                new Dictionary<string, double> { ["errorRate"] = 0.381, ["p95Ms"] = 2950, ["poolPct"] = 100, ["requests"] = 590 },
                "[simulated] error rate rose from 0.4% to 38.1% after the deploy"),
            VerificationResultKind.Inconclusive => new VerificationResult(VerificationResultKind.Inconclusive, Baseline,
                new Dictionary<string, double> { ["errorRate"] = 0, ["p95Ms"] = 0, ["poolPct"] = 0, ["requests"] = 3 },
                "[simulated] too little traffic in the post-deploy window to decide"),
            _ => new VerificationResult(VerificationResultKind.Passed, Baseline,
                new Dictionary<string, double> { ["errorRate"] = 0.003, ["p95Ms"] = 172, ["poolPct"] = 20, ["requests"] = 610 },
                "[simulated] golden signals within baseline"),
        };
    }
}
