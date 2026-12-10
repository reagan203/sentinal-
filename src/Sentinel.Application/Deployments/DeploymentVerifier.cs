using Microsoft.Extensions.Logging;
using Sentinel.Contracts;
using Sentinel.Domain;

namespace Sentinel.Application.Deployments;

public sealed partial class DeploymentVerifier : IDeploymentVerifier
{
    private const int depWindowSecs = 60;
    private const int depWarmUpSecs = 10;
    private const int metMinRequests = 50;
    private const double metErrRateThreshold = 0.01;
    private const double metPoolPctThreshold = 70.0;
    private const double metP95Threshold = 2000.0;

    private readonly ITelemetryQuery _metTelemetry;
    private readonly IClock _tsClock;
    private readonly ILogger<DeploymentVerifier> _depLogger;

    public DeploymentVerifier(ITelemetryQuery metTelemetry, IClock tsClock, ILogger<DeploymentVerifier> depLogger)
    {
        _metTelemetry = metTelemetry;
        _tsClock = tsClock;
        _depLogger = depLogger;
    }

    public async Task<VerificationResult> VerifyAsync(Guid depId, CancellationToken ct)
    {
        var tsNow = _tsClock.UtcNow;
        var tsPostStart = tsNow.AddSeconds(-(depWindowSecs + depWarmUpSecs));
        var tsPostEnd = tsNow.AddSeconds(-depWarmUpSecs);

        var tsBaselineStart = tsPostStart.AddSeconds(-depWindowSecs);
        var tsBaselineEnd = tsPostStart;

        LogVerifying(_depLogger, depId);

        if (tsPostEnd > tsNow.AddSeconds(-depWarmUpSecs))
        {
            return new VerificationResult(VerificationResultKind.Pending,
                new Dictionary<string, double>(), new Dictionary<string, double>(),
                $"Waiting for {depWindowSecs}s post-deploy window + {depWarmUpSecs}s warm-up");
        }

        var metBaseline = new Dictionary<string, double>();
        var metPost = new Dictionary<string, double>();

        try
        {
            await CollectMetricsAsync("payments-api", tsBaselineStart, tsBaselineEnd, metBaseline, ct);
            await CollectMetricsAsync("payments-api", tsPostStart, tsPostEnd, metPost, ct);
        }
        catch (TelemetryUnavailableException ex)
        {
            LogTelemetryUnavailable(_depLogger, ex.Message);
            return new VerificationResult(VerificationResultKind.Inconclusive,
                metBaseline, metPost, $"Telemetry unavailable: {ex.Message}");
        }

        var metRequests = metPost.GetValueOrDefault("requests");
        if (metRequests < metMinRequests)
        {
            return new VerificationResult(VerificationResultKind.Inconclusive,
                metBaseline, metPost, $"Insufficient traffic: {metRequests:F0} requests (min {metMinRequests})");
        }

        var metErrRate = metPost.GetValueOrDefault("errorRate");
        var metPoolPct = metPost.GetValueOrDefault("poolPct");
        var metP95Ms = metPost.GetValueOrDefault("p95Ms");

        if (metErrRate > metErrRateThreshold)
        {
            return new VerificationResult(VerificationResultKind.Failed,
                metBaseline, metPost,
                $"Error rate still elevated: {metErrRate:P2} (threshold {metErrRateThreshold:P0})");
        }

        if (metPoolPct > metPoolPctThreshold)
        {
            return new VerificationResult(VerificationResultKind.Failed,
                metBaseline, metPost,
                $"Pool usage still high: {metPoolPct:F1}% (threshold {metPoolPctThreshold:F0}%)");
        }

        if (metP95Ms > metP95Threshold)
        {
            return new VerificationResult(VerificationResultKind.Failed,
                metBaseline, metPost,
                $"p95 latency still elevated: {metP95Ms:F0}ms (threshold {metP95Threshold:F0}ms)");
        }

        return new VerificationResult(VerificationResultKind.Passed,
            metBaseline, metPost,
            $"Recovery confirmed: error_rate={metErrRate:P2}, pool={metPoolPct:F1}%, p95={metP95Ms:F0}ms");
    }

    private async Task CollectMetricsAsync(string incService, DateTimeOffset tsFrom, DateTimeOffset tsTo,
        Dictionary<string, double> metBucket, CancellationToken ct)
    {
        var metErrSeries = await _metTelemetry.GetMetricSeriesAsync(incService, MetricNames.ErrorRate, tsFrom, tsTo, ct);
        if (metErrSeries.Count > 0) metBucket["errorRate"] = metErrSeries.Average(p => p.Value);

        var metP95Series = await _metTelemetry.GetMetricSeriesAsync(incService, MetricNames.P95LatencyMs, tsFrom, tsTo, ct);
        if (metP95Series.Count > 0) metBucket["p95Ms"] = metP95Series.Average(p => p.Value);

        var metPoolSeries = await _metTelemetry.GetMetricSeriesAsync(incService, MetricNames.PoolUsagePct, tsFrom, tsTo, ct);
        if (metPoolSeries.Count > 0) metBucket["poolPct"] = metPoolSeries.Average(p => p.Value);

        var metReqSeries = await _metTelemetry.GetMetricSeriesAsync(incService, MetricNames.RequestCount, tsFrom, tsTo, ct);
        if (metReqSeries.Count > 0) metBucket["requests"] = metReqSeries.Sum(p => p.Value);
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "DeploymentVerifier: checking deployment {DeploymentId}")]
    private static partial void LogVerifying(ILogger logger, Guid deploymentId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "DeploymentVerifier: telemetry unavailable — {Message}")]
    private static partial void LogTelemetryUnavailable(ILogger logger, string message);
}
