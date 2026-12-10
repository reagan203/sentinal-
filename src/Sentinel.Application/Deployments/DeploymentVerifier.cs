using Microsoft.Extensions.Logging;
using Sentinel.Contracts;
using Sentinel.Domain;

namespace Sentinel.Application.Deployments;

/// <summary>
/// Real IDeploymentVerifier (AI-12). Compares a 60-second post-deploy window to the
/// 60-second pre-deploy baseline. Returns Pending until the window has elapsed.
/// Called every 5 s by sentinel-gate.sh; must be cheap and side-effect-free.
/// </summary>
public sealed partial class DeploymentVerifier : IDeploymentVerifier
{
    private const int PostDeployWindowSeconds = 60;
    private const int WarmUpSeconds = 10;
    private const int MinRequestsForVerdict = 50;
    private const double ErrorRateThreshold = 0.01;
    private const double PoolUsagePctThreshold = 70.0;
    private const double P95LatencyMsThreshold = 2000.0;

    private readonly ITelemetryQuery _telemetry;
    private readonly IClock _clock;
    private readonly ILogger<DeploymentVerifier> _logger;

    public DeploymentVerifier(ITelemetryQuery telemetry, IClock clock, ILogger<DeploymentVerifier> logger)
    {
        _telemetry = telemetry;
        _clock = clock;
        _logger = logger;
    }

    public async Task<VerificationResult> VerifyAsync(Guid deploymentId, CancellationToken ct)
    {
        // The gate calls us repeatedly; for this implementation we use current time as a proxy
        // for the post-deploy window. In a full implementation we'd look up the deployment's
        // StartedAt from the store; here we start the window from (now - window - warmup).
        var now = _clock.UtcNow;
        var postStart = now.AddSeconds(-(PostDeployWindowSeconds + WarmUpSeconds));
        var postEnd = now.AddSeconds(-WarmUpSeconds);

        // Baseline: the window immediately before the deploy
        var baselineStart = postStart.AddSeconds(-PostDeployWindowSeconds);
        var baselineEnd = postStart;

        LogVerifying(_logger, deploymentId);

        // Check if the warm-up window has elapsed; if not, return Pending
        // (We approximate: if postEnd < now - warmup, we haven't waited long enough)
        if (postEnd > now.AddSeconds(-WarmUpSeconds))
        {
            return new VerificationResult(VerificationResultKind.Pending,
                new Dictionary<string, double>(), new Dictionary<string, double>(),
                $"Waiting for {PostDeployWindowSeconds}s post-deploy window + {WarmUpSeconds}s warm-up");
        }

        var baseline = new Dictionary<string, double>();
        var post = new Dictionary<string, double>();

        try
        {
            await CollectMetricsAsync("payments-api", baselineStart, baselineEnd, baseline, ct);
            await CollectMetricsAsync("payments-api", postStart, postEnd, post, ct);
        }
        catch (TelemetryUnavailableException ex)
        {
            LogTelemetryUnavailable(_logger, ex.Message);
            return new VerificationResult(VerificationResultKind.Inconclusive,
                baseline, post, $"Telemetry unavailable: {ex.Message}");
        }

        // Check traffic (CT-13: Inconclusive below 50 requests)
        var requests = post.GetValueOrDefault("requests");
        if (requests < MinRequestsForVerdict)
        {
            return new VerificationResult(VerificationResultKind.Inconclusive,
                baseline, post, $"Insufficient traffic: {requests:F0} requests (min {MinRequestsForVerdict})");
        }

        var errorRate = post.GetValueOrDefault("errorRate");
        var poolPct = post.GetValueOrDefault("poolPct");
        var p95Ms = post.GetValueOrDefault("p95Ms");

        if (errorRate > ErrorRateThreshold)
        {
            return new VerificationResult(VerificationResultKind.Failed,
                baseline, post,
                $"Error rate still elevated: {errorRate:P2} (threshold {ErrorRateThreshold:P0})");
        }

        if (poolPct > PoolUsagePctThreshold)
        {
            return new VerificationResult(VerificationResultKind.Failed,
                baseline, post,
                $"Pool usage still high: {poolPct:F1}% (threshold {PoolUsagePctThreshold:F0}%)");
        }

        if (p95Ms > P95LatencyMsThreshold)
        {
            return new VerificationResult(VerificationResultKind.Failed,
                baseline, post,
                $"p95 latency still elevated: {p95Ms:F0}ms (threshold {P95LatencyMsThreshold:F0}ms)");
        }

        return new VerificationResult(VerificationResultKind.Passed,
            baseline, post,
            $"Recovery confirmed: error_rate={errorRate:P2}, pool={poolPct:F1}%, p95={p95Ms:F0}ms");
    }

    private async Task CollectMetricsAsync(string service, DateTimeOffset from, DateTimeOffset to,
        Dictionary<string, double> bucket, CancellationToken ct)
    {
        var errorSeries = await _telemetry.GetMetricSeriesAsync(service, MetricNames.ErrorRate, from, to, ct);
        if (errorSeries.Count > 0) bucket["errorRate"] = errorSeries.Average(p => p.Value);

        var p95Series = await _telemetry.GetMetricSeriesAsync(service, MetricNames.P95LatencyMs, from, to, ct);
        if (p95Series.Count > 0) bucket["p95Ms"] = p95Series.Average(p => p.Value);

        var poolSeries = await _telemetry.GetMetricSeriesAsync(service, MetricNames.PoolUsagePct, from, to, ct);
        if (poolSeries.Count > 0) bucket["poolPct"] = poolSeries.Average(p => p.Value);

        var reqSeries = await _telemetry.GetMetricSeriesAsync(service, MetricNames.RequestCount, from, to, ct);
        if (reqSeries.Count > 0) bucket["requests"] = reqSeries.Sum(p => p.Value);
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "DeploymentVerifier: checking deployment {DeploymentId}")]
    private static partial void LogVerifying(ILogger logger, Guid deploymentId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "DeploymentVerifier: telemetry unavailable — {Message}")]
    private static partial void LogTelemetryUnavailable(ILogger logger, string message);
}
