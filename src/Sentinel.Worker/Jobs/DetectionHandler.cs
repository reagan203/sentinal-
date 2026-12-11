using Microsoft.EntityFrameworkCore;
using Sentinel.Application.Detection;
using Sentinel.Contracts;
using Sentinel.Domain;
using Sentinel.Infrastructure.Jobs;
using Sentinel.Infrastructure.Persistence;
using Sentinel.Infrastructure.Remediations;

namespace Sentinel.Worker.Jobs;

public sealed partial class DetectionHandler(
    IDbContextFactory<SentinelDbContext> contexts,
    ITelemetryQuery telemetry,
    IncidentCommands incidents,
    IClock clock,
    ILogger<DetectionHandler> logger) : IJobHandler
{
    public const string detKind = "detection.evaluate";
    public static readonly TimeSpan durEvery = TimeSpan.FromSeconds(30);

    private static readonly IncidentState[] _incClosed =
        [IncidentState.Resolved, IncidentState.Closed, IncidentState.Rejected, IncidentState.RolledBack];

    public string Kind => detKind;

    public async Task HandleAsync(JobContext context, CancellationToken ct)
    {
        await EvaluateAllAsync(ct);
        context.Then(Kind, notBefore: clock.UtcNow + durEvery);
    }

    public async Task<int> EvaluateAllAsync(CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var detRules = await db.DetectionRules.AsNoTracking().Where(r => r.Enabled)
            .Join(db.Services, r => r.ServiceId, s => s.Id, (r, s) => new { Rule = r, s.Name })
            .ToListAsync(ct);

        var incOpened = 0;
        var tsNow = clock.UtcNow;
        foreach (var detItem in detRules)
        {
            var tsFrom = tsNow - (DetectionEvaluator.durWindow * Math.Max(1, detItem.Rule.Windows));
            var metValues = await telemetry.GetMetricSeriesAsync(detItem.Name, DetectionEvaluator.MetricFor(detItem.Rule.Kind), tsFrom, tsNow, ct);
            var metCounts = detItem.Rule.MinRequests > 0
                ? await telemetry.GetMetricSeriesAsync(detItem.Name, MetricNames.RequestCount, tsFrom, tsNow, ct)
                : [];
            var detBreach = DetectionEvaluator.Evaluate(detItem.Rule, detItem.Name, metValues, metCounts, tsNow);
            if (detBreach is null) continue;

            var detFingerprint = DetectionEvaluator.Fingerprint(detItem.Name, detItem.Rule.Kind);
            var tsDedup = tsNow - DetectionEvaluator.durDedup;
            var incDuplicate = await db.Incidents.AsNoTracking()
                .AnyAsync(i => i.Fingerprint == detFingerprint && (!_incClosed.Contains(i.State) || i.StartedAt > tsDedup), ct);
            if (incDuplicate) continue;

            var incId = await incidents.CreateCoreAsync(detItem.Rule.ServiceId, detBreach.Title, Severity.High, detFingerprint, detItem.Rule.Kind.ToString(), ct);
            await incidents.InvestigateAsync(incId.ToString(), ct);
            LogOpened(logger, detFingerprint, detBreach.Value, detBreach.Threshold);
            incOpened++;
        }

        return incOpened;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Detection rule {Fingerprint} breached ({Value} > {Threshold}); incident opened")]
    private static partial void LogOpened(ILogger logger, string fingerprint, double value, double threshold);
}

public sealed class ScheduleDetectionOnStart(IDbContextFactory<SentinelDbContext> contexts) : IWorkerStartupTask
{
    public Task RunAsync(CancellationToken ct) => TelemetryPruneHandler.EnsureScheduledAsync(contexts, ct, DetectionHandler.detKind);
}
