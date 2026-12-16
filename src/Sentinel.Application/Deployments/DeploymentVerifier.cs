using System.Globalization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Sentinel.Application.Orchestration;
using Sentinel.Contracts;
using Sentinel.Domain;

namespace Sentinel.Application.Deployments;

public sealed partial class DeploymentVerifier : IDeploymentVerifier
{
    public static readonly TimeSpan depWarmUp = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan depWindow = TimeSpan.FromSeconds(60);
    public static readonly TimeSpan depFreshness = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan depReadyAfter = depWarmUp + depWindow + depFreshness;

    public const double metMinRequests = 50;
    public const double metErrRateThreshold = 0.01;
    public const double metPoolPctThreshold = 70.0;
    public const double metP95Threshold = 2000.0;

    public const string metKeyErrorRate = "errorRate";
    public const string metKeyP95 = "p95Ms";
    public const string metKeyPool = "poolPct";
    public const string metKeyRequests = "requests";

    private readonly ITelemetryQuery _metTelemetry;
    private readonly IDeploymentCatalog _depCatalog;
    private readonly IClock _tsClock;
    private readonly ILogger<DeploymentVerifier> _depLogger;
    private readonly OrchestrationOptions _cfgOpts;

    public DeploymentVerifier(
        ITelemetryQuery metTelemetry, IDeploymentCatalog depCatalog, IClock tsClock, ILogger<DeploymentVerifier> depLogger,
        IOptions<OrchestrationOptions>? cfgOpts = null)
    {
        _metTelemetry = metTelemetry;
        _depCatalog = depCatalog;
        _tsClock = tsClock;
        _depLogger = depLogger;
        _cfgOpts = cfgOpts?.Value ?? new OrchestrationOptions();
    }

    public async Task<VerificationResult> VerifyAsync(Guid depId, CancellationToken ct)
    {
        var depFacts = await _depCatalog.GetAsync(depId, ct) ?? throw new NotFoundException("Deployment", depId);
        LogVerifying(_depLogger, depId, depFacts.ServiceName, depFacts.Environment);

        var tsNow = _tsClock.UtcNow;
        var tsReady = depFacts.DeployedAt + depReadyAfter;
        var metBaseline = new Dictionary<string, double>();
        var metPost = new Dictionary<string, double>();

        if (tsNow < tsReady)
        {
            var durLeft = Math.Ceiling((tsReady - tsNow).TotalSeconds);
            return new VerificationResult(VerificationResultKind.Pending, metBaseline, metPost,
                Invariant($"Waiting for the post-deploy window: {durLeft:0} s left"));
        }

        var tsPostStart = depFacts.DeployedAt + depWarmUp;
        var tsPostEnd = tsPostStart + depWindow;
        var tsBaselineStart = depFacts.DeployedAt - depWindow;
        var depIsProduction = string.Equals(depFacts.Environment, _cfgOpts.cfgProductionEnvironment, StringComparison.OrdinalIgnoreCase);

        try
        {
            await CollectAsync(depFacts, tsBaselineStart, depFacts.DeployedAt, metBaseline, ct);
            if (depIsProduction)
                return await JudgeStreakAsync(depFacts, metBaseline, tsNow, ct);

            await CollectAsync(depFacts, tsPostStart, tsPostEnd, metPost, ct);
        }
        catch (TelemetryUnavailableException ex)
        {
            LogTelemetryUnavailable(_depLogger, ex, depId);
            return new VerificationResult(VerificationResultKind.Inconclusive, metBaseline, metPost,
                $"Telemetry unavailable: {ex.Message}");
        }

        return Judge(metBaseline, metPost);
    }

    public static VerificationResult Judge(IReadOnlyDictionary<string, double> metBaseline, IReadOnlyDictionary<string, double> metPost)
    {
        var metMissing = new[] { metKeyRequests, metKeyErrorRate, metKeyP95, metKeyPool }.Where(k => !metPost.ContainsKey(k)).ToList();
        if (metMissing.Count > 0)
        {
            return new VerificationResult(VerificationResultKind.Inconclusive, metBaseline, metPost,
                $"No post-deploy data for {string.Join(", ", metMissing)}");
        }

        var metRequests = metPost[metKeyRequests];
        if (metRequests < metMinRequests)
        {
            return new VerificationResult(VerificationResultKind.Inconclusive, metBaseline, metPost,
                Invariant($"Insufficient traffic: {metRequests:0} requests in the window (minimum {metMinRequests:0})"));
        }

        var metFailures = new List<string>();
        var metErrRate = metPost[metKeyErrorRate];
        var metPoolPct = metPost[metKeyPool];
        var metP95Ms = metPost[metKeyP95];

        if (metErrRate > metErrRateThreshold)
            metFailures.Add(Invariant($"error rate {metErrRate:P2} > {metErrRateThreshold:P0}{Was(metBaseline, metKeyErrorRate, "P2")}"));
        if (metPoolPct > metPoolPctThreshold)
            metFailures.Add(Invariant($"pool usage {metPoolPct:F1}% > {metPoolPctThreshold:F0}%{Was(metBaseline, metKeyPool, "F1")}"));
        if (metP95Ms > metP95Threshold)
            metFailures.Add(Invariant($"p95 {metP95Ms:F0} ms > {metP95Threshold:F0} ms{Was(metBaseline, metKeyP95, "F0")}"));

        if (metFailures.Count > 0)
            return new VerificationResult(VerificationResultKind.Failed, metBaseline, metPost, string.Join("; ", metFailures));

        return new VerificationResult(VerificationResultKind.Passed, metBaseline, metPost,
            Invariant($"Healthy: error rate {metErrRate:P2}, pool {metPoolPct:F1}%, p95 {metP95Ms:F0} ms over {metRequests:0} requests"));
    }

    private async Task<VerificationResult> JudgeStreakAsync(
        DeploymentFacts depFacts, Dictionary<string, double> metBaseline, DateTimeOffset tsNow, CancellationToken ct)
    {
        var metNeeded = Math.Max(1, _cfgOpts.cfgHealthyMinutes);
        var tsLatestEnd = tsNow - depFreshness;
        var tsEarliest = depFacts.DeployedAt + depWarmUp;
        var metMinutes = new List<VerificationResult>();
        for (var metIndex = 0; metIndex < metNeeded; metIndex++)
        {
            var tsEnd = tsLatestEnd - (depWindow * metIndex);
            var tsStart = tsEnd - depWindow;
            if (tsStart < tsEarliest) break;

            var metMinute = new Dictionary<string, double>();
            await CollectAsync(depFacts, tsStart, tsEnd, metMinute, ct);
            metMinutes.Add(Judge(metBaseline, metMinute));
        }

        return StreakVerdict(metMinutes, metNeeded, metBaseline);
    }

    public static VerificationResult StreakVerdict(IReadOnlyList<VerificationResult> metMinutesNewestFirst, int metNeeded, IReadOnlyDictionary<string, double> metBaseline)
    {
        var metStreak = metMinutesNewestFirst.TakeWhile(m => m.Result == VerificationResultKind.Passed).Count();
        var metLatest = metMinutesNewestFirst.Count > 0 ? metMinutesNewestFirst[0].Post : new Dictionary<string, double>();
        if (metStreak >= metNeeded)
            return new VerificationResult(VerificationResultKind.Passed, metBaseline, metLatest,
                Invariant($"{metNeeded} consecutive healthy minutes. {metMinutesNewestFirst[0].Reason}"));

        if (metMinutesNewestFirst.Count < metNeeded && metStreak == metMinutesNewestFirst.Count)
            return new VerificationResult(VerificationResultKind.Pending, metBaseline, metLatest,
                Invariant($"Healthy streak {metStreak} of {metNeeded} minutes so far"));

        var metBreak = metMinutesNewestFirst[metStreak];
        return new VerificationResult(VerificationResultKind.Inconclusive, metBaseline, metLatest,
            Invariant($"Healthy streak reset at {metStreak} of {metNeeded} minutes: {metBreak.Reason}"));
    }

    private async Task CollectAsync(DeploymentFacts depFacts, DateTimeOffset tsFrom, DateTimeOffset tsTo, Dictionary<string, double> metBucket, CancellationToken ct)
    {
        var metErr = await _metTelemetry.GetMetricSeriesAsync(depFacts.ServiceName, MetricNames.ErrorRate, tsFrom, tsTo, depFacts.Environment, ct);
        if (metErr.Count > 0) metBucket[metKeyErrorRate] = metErr.Average(p => p.Value);

        var metP95 = await _metTelemetry.GetMetricSeriesAsync(depFacts.ServiceName, MetricNames.P95LatencyMs, tsFrom, tsTo, depFacts.Environment, ct);
        if (metP95.Count > 0) metBucket[metKeyP95] = metP95.Average(p => p.Value);

        var metPool = await _metTelemetry.GetMetricSeriesAsync(depFacts.ServiceName, MetricNames.PoolUsagePct, tsFrom, tsTo, depFacts.Environment, ct);
        if (metPool.Count > 0) metBucket[metKeyPool] = metPool.Average(p => p.Value);

        var metReq = await _metTelemetry.GetMetricSeriesAsync(depFacts.ServiceName, MetricNames.RequestCount, tsFrom, tsTo, depFacts.Environment, ct);
        if (metReq.Count > 0) metBucket[metKeyRequests] = Math.Round(metReq.Sum(p => p.Value));
    }

    private static string Was(IReadOnlyDictionary<string, double> metBaseline, string metKey, string txtFormat) =>
        metBaseline.TryGetValue(metKey, out var metValue)
            ? string.Format(CultureInfo.InvariantCulture, $" (baseline {{0:{txtFormat}}})", metValue)
            : string.Empty;

    private static string Invariant(FormattableString txtValue) => txtValue.ToString(CultureInfo.InvariantCulture);

    [LoggerMessage(Level = LogLevel.Debug, Message = "DeploymentVerifier: checking deployment {DeploymentId} of {Service} in {Environment}")]
    private static partial void LogVerifying(ILogger logger, Guid deploymentId, string service, string environment);

    [LoggerMessage(Level = LogLevel.Warning, Message = "DeploymentVerifier: telemetry unavailable for deployment {DeploymentId}")]
    private static partial void LogTelemetryUnavailable(ILogger logger, Exception ex, Guid deploymentId);
}
