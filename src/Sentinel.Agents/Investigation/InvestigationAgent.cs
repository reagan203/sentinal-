using Microsoft.Extensions.Logging;
using Sentinel.Application.Orchestration;
using Sentinel.Contracts;
using Sentinel.Domain;
using Sentinel.Domain.Entities;

using Sentinel.Agents.Prompts;

namespace Sentinel.Agents.Investigation;

public sealed partial class InvestigationAgent : AgentBase
{
    private static readonly TimeSpan durIngestLag = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan durLookBack = TimeSpan.FromMinutes(10);
    private const int evtLogLimit = 50;
    private const int evtLogSample = 10;
    private const int evtLogChars = 500;
    private const int evtPoolLogLimit = 20;
    private const int evtTraceLimit = 10;
    private const int evtSample = 5;

    private static readonly string[] _metNames = [MetricNames.ErrorRate, MetricNames.P95LatencyMs, MetricNames.PoolUsagePct, MetricNames.RequestRate];

    private readonly ITelemetryQuery _metTelemetry;

    public InvestigationAgent(ILlmProvider agtLlm, IClock tsClock, ITelemetryQuery metTelemetry,
        ILogger<InvestigationAgent> agtLogger) : base(agtLlm, tsClock, agtLogger)
    {
        _metTelemetry = metTelemetry;
    }

    public override string Name => AgentNames.Investigation;

    protected override string PromptTemplate => PromptCatalog.For(Name).Text;

    public override async Task<AgentResult> ExecuteAsync(AgentContext ctx, CancellationToken ct)
    {
        var tsTo = _tsClock.UtcNow - durIngestLag;
        var tsFrom = tsTo - durLookBack;
        var evtItems = new List<EvidenceItem>();

        foreach (var metName in _metNames)
        {
            await CollectAsync(metName, async () =>
            {
                var metSeries = await _metTelemetry.GetMetricSeriesAsync(ctx.ServiceName, metName, tsFrom, tsTo, ct);
                if (metSeries.Count == 0) return;
                var metLatest = metSeries[^1];
                evtItems.Add(MakeEvidence(ctx, EvidenceType.Metric, "prometheus", $"metric:{metName}", new
                {
                    metric = metName,
                    latestValue = metLatest.Value,
                    peakValue = metSeries.Max(p => p.Value),
                    saturated = metSeries.Any(p => p.Labels.TryGetValue(MetricNames.Labels.Saturated, out var sat) && sat == "true"),
                    points = metSeries.Count,
                    windowFrom = tsFrom,
                    windowTo = tsTo,
                }));
            });
        }

        await CollectAsync(MetricNames.TrafficAbsent, async () =>
        {
            var metAbsent = await _metTelemetry.GetMetricSeriesAsync(ctx.ServiceName, MetricNames.TrafficAbsent, tsFrom, tsTo, ct);
            if (metAbsent.Count > 0 && metAbsent.All(p => p.Value >= 1.0))
                evtItems.Add(MakeEvidence(ctx, EvidenceType.Metric, "prometheus", "metric:traffic_absent",
                    new { metric = MetricNames.TrafficAbsent, absent = true, note = "No request traffic detected" }));
        });

        await CollectAsync("logs", async () =>
        {
            var evtLogs = await _metTelemetry.SearchLogsAsync(ctx.ServiceName, null, tsFrom, tsTo, evtLogLimit, ct);
            if (evtLogs.Count > 0)
                evtItems.Add(MakeEvidence(ctx, EvidenceType.Log, "postgres:TelemetryLogs", "logs:recent",
                    new { count = evtLogs.Count, sample = evtLogs.TakeLast(evtLogSample).Select(l => new { l.Timestamp, l.Severity, Body = Truncate(l.Body, evtLogChars) }) }));
        });

        await CollectAsync("logs:pool", async () =>
        {
            var evtPoolLogs = await _metTelemetry.SearchLogsAsync(ctx.ServiceName, "connection pool", tsFrom, tsTo, evtPoolLogLimit, ct);
            if (evtPoolLogs.Count > 0)
                evtItems.Add(MakeEvidence(ctx, EvidenceType.Log, "postgres:TelemetryLogs", "logs:pool",
                    new { count = evtPoolLogs.Count, messages = evtPoolLogs.Select(l => Truncate(l.Body, evtLogChars)).Distinct().Take(evtSample) }));
        });

        await CollectAsync("traces", async () =>
        {
            var metTraces = await _metTelemetry.GetSlowTracesAsync(ctx.ServiceName, tsFrom, tsTo, evtTraceLimit, ct);
            if (metTraces.Count > 0)
                evtItems.Add(MakeEvidence(ctx, EvidenceType.Trace, "postgres:TelemetrySpans", "traces:slow",
                    new { count = metTraces.Count, slowestMs = metTraces.Max(t => t.DurationMs), sample = metTraces.Take(evtSample).Select(t => new { t.TraceId, t.RootName, t.DurationMs, t.SlowestSpanName }) }));
        });

        var ctxEnriched = ctx with { Evidence = [.. ctx.Evidence, .. evtItems] };
        var agtResult = await CompleteAsync(ctx, RenderPrompt(ctxEnriched), evtItems, ct);
        if (agtResult.Succeeded || evtItems.Count == 0) return agtResult;

        return agtResult with
        {
            Succeeded = true,
            Summary = $"Collected {evtItems.Count} evidence item(s); no model summary ({agtResult.Summary})",
        };
    }

    private async Task CollectAsync(string evtWhat, Func<Task> evtCollect)
    {
        try
        {
            await evtCollect();
        }
        catch (TelemetryUnavailableException ex)
        {
            LogTelemetryUnavailable(_agtLogger, ex, evtWhat);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "InvestigationAgent: telemetry unavailable for {What}")]
    private static partial void LogTelemetryUnavailable(ILogger logger, Exception ex, string what);
}
