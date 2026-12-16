using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Sentinel.Application.Detection;
using Sentinel.Contracts;
using Sentinel.Domain;
using Sentinel.Domain.Entities;
using Sentinel.Infrastructure.Jobs;
using Sentinel.Infrastructure.Persistence;
using Sentinel.Infrastructure.Remediations;

namespace Sentinel.Worker.Jobs;

public sealed partial class DetectionHandler(
    IDbContextFactory<SentinelDbContext> contexts,
    ITelemetryQuery telemetry,
    IncidentCommands incidents,
    IIncidentStore store,
    IEventPublisher events,
    IClock clock,
    ILogger<DetectionHandler> logger) : IJobHandler
{
    public const string detKind = "detection.evaluate";
    public static readonly TimeSpan durEvery = TimeSpan.FromSeconds(30);

    /// <summary>Metric series read at the same time.</summary>
    private const int metMaxParallel = 8;

    private static readonly IncidentState[] _incClosed =
        [IncidentState.Resolved, IncidentState.Closed, IncidentState.Rejected, IncidentState.RolledBack];

    // A human has these: a breach of another rule is news to them, so it opens its own incident.
    private static readonly IncidentState[] _incHandedOver = [IncidentState.Escalated, IncidentState.NeedsHumanInvestigation];

    // When one fault breaches several rules at once, the incident is named after the symptom users notice first.
    private static readonly DetectionRuleKind[] _detPriority = [DetectionRuleKind.ErrorRate, DetectionRuleKind.LatencyP95, DetectionRuleKind.PoolUsage];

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

        var tsNow = clock.UtcNow;
        (string Service, string Metric, DateTimeOffset From) ValuesOf(string svcName, DetectionRule rule) => (svcName, DetectionEvaluator.MetricFor(rule.Kind), WindowStart(rule, tsNow));
        (string Service, string Metric, DateTimeOffset From) CountsOf(string svcName, DetectionRule rule) => (svcName, MetricNames.RequestCount, WindowStart(rule, tsNow));
        var metSeries = await ReadSeriesAsync(
            detRules.Select(r => ValuesOf(r.Name, r.Rule)).Concat(detRules.Where(r => r.Rule.MinRequests > 0).Select(r => CountsOf(r.Name, r.Rule))), tsNow, ct);

        var detBreaches = new List<(Guid ServiceId, string Service, DetectionBreach Breach)>();
        foreach (var detItem in detRules)
        {
            var metValues = metSeries[ValuesOf(detItem.Name, detItem.Rule)];
            var metCounts = detItem.Rule.MinRequests > 0 ? metSeries[CountsOf(detItem.Name, detItem.Rule)] : [];
            var detBreach = DetectionEvaluator.Evaluate(detItem.Rule, detItem.Name, metValues, metCounts, tsNow);
            if (detBreach is not null) detBreaches.Add((detItem.Rule.ServiceId, detItem.Name, detBreach));
        }

        var incOpened = 0;
        foreach (var detGroup in detBreaches.GroupBy(b => (b.ServiceId, b.Service)))
        {
            if (await HandleServiceAsync(db, detGroup.Key.ServiceId, detGroup.Key.Service,
                    detGroup.Select(b => b.Breach).OrderBy(b => Array.IndexOf(_detPriority, b.Kind)).ToList(), tsNow, ct))
                incOpened++;
        }

        return incOpened;
    }

    private static DateTimeOffset WindowStart(DetectionRule rule, DateTimeOffset tsNow) => tsNow - (DetectionEvaluator.durWindow * Math.Max(1, rule.Windows));

    /// <summary>Every series the rules need, each read once: rules of one service share its request count.</summary>
    private async Task<IReadOnlyDictionary<(string Service, string Metric, DateTimeOffset From), IReadOnlyList<MetricPoint>>> ReadSeriesAsync(
        IEnumerable<(string Service, string Metric, DateTimeOffset From)> wanted, DateTimeOffset tsNow, CancellationToken ct)
    {
        var read = new ConcurrentDictionary<(string Service, string Metric, DateTimeOffset From), IReadOnlyList<MetricPoint>>();
        await Parallel.ForEachAsync(wanted.Distinct(), new ParallelOptions { MaxDegreeOfParallelism = metMaxParallel, CancellationToken = ct }, async (key, token) =>
            read[key] = await telemetry.GetMetricSeriesAsync(key.Service, key.Metric, key.From, tsNow, token));
        return read;
    }

    /// <summary>
    /// One fault usually breaches several rules, so the breaches of a service share one incident: the one Sentinel is
    /// still working on, or one opened less than 15 minutes ago. Each extra breach is added to it once, as evidence.
    /// </summary>
    private async Task<bool> HandleServiceAsync(SentinelDbContext db, Guid svcId, string svcName, List<DetectionBreach> detBreaches, DateTimeOffset tsNow, CancellationToken ct)
    {
        var tsDedup = tsNow - DetectionEvaluator.durDedup;
        var detPrefix = DetectionEvaluator.FingerprintPrefix(svcName);
        var incRecent = await db.Incidents.AsNoTracking()
            .Where(i => i.ServiceId == svcId && i.Fingerprint.StartsWith(detPrefix) && (!_incClosed.Contains(i.State) || i.StartedAt > tsDedup))
            .OrderByDescending(i => i.StartedAt).Select(i => new { i.Id, i.State, i.StartedAt, i.Fingerprint }).ToListAsync(ct);

        // As before, a rule whose own incident is still open stays quiet, also while a human has it.
        detBreaches = detBreaches.Where(b => incRecent.TrueForAll(i => i.Fingerprint != DetectionEvaluator.Fingerprint(svcName, b.Kind))).ToList();
        if (detBreaches.Count == 0) return false;

        var incShared = incRecent.Find(i => i.StartedAt > tsDedup || !(_incHandedOver.Contains(i.State) || _incClosed.Contains(i.State)));
        var incOpened = incShared is null;
        Guid incId;
        if (incShared is not null)
        {
            if (_incClosed.Contains(incShared.State)) return false;
            incId = incShared.Id;
        }
        else
        {
            var detFirst = detBreaches[0];
            var detFingerprint = DetectionEvaluator.Fingerprint(svcName, detFirst.Kind);
            incId = await incidents.CreateCoreAsync(svcId, detFirst.Title, Severity.High, detFingerprint, detFirst.Kind.ToString(), ct);
            LogOpened(logger, detFingerprint, detFirst.Value, detFirst.Threshold);
            detBreaches.RemoveAt(0);
        }

        foreach (var detBreach in detBreaches)
            await AddBreachAsync(db, incId, svcName, detBreach, tsNow, ct);
        if (incOpened) await incidents.InvestigateAsync(incId.ToString(), ct);
        return incOpened;
    }

    private async Task AddBreachAsync(SentinelDbContext db, Guid incId, string svcName, DetectionBreach detBreach, DateTimeOffset tsNow, CancellationToken ct)
    {
        var detFingerprint = DetectionEvaluator.Fingerprint(svcName, detBreach.Kind);
        if (await db.Evidence.AnyAsync(e => e.IncidentId == incId && e.ToolCallId == detFingerprint, ct)) return;

        var evtItem = new EvidenceItem(Guid.NewGuid(), incId, EvidenceType.Metric, "detection", detFingerprint,
            JsonSerializer.Serialize(new { rule = detBreach.Kind.ToString(), value = detBreach.Value, threshold = detBreach.Threshold, summary = detBreach.Title }), tsNow);
        await store.AppendEvidenceAsync(incId, [evtItem], ct);
        await events.PublishAsync(new IncidentEvent
        {
            IncidentId = incId, Type = IncidentEventTypes.EvidenceCollected,
            Payload = JsonSerializer.Serialize(new { evidenceId = evtItem.Id, type = evtItem.Type.ToString(), source = evtItem.Source, summary = detBreach.Title }),
        }, ct);
        LogJoined(logger, detFingerprint, incId);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Detection rule {Fingerprint} breached too; added to incident {IncidentId}")]
    private static partial void LogJoined(ILogger logger, string fingerprint, Guid incidentId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Detection rule {Fingerprint} breached ({Value} > {Threshold}); incident opened")]
    private static partial void LogOpened(ILogger logger, string fingerprint, double value, double threshold);
}

public sealed class ScheduleDetectionOnStart(IDbContextFactory<SentinelDbContext> contexts) : IWorkerStartupTask
{
    public Task RunAsync(CancellationToken ct) => TelemetryPruneHandler.EnsureScheduledAsync(contexts, ct, DetectionHandler.detKind);
}
