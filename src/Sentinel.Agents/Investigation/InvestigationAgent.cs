using Microsoft.Extensions.Logging;
using Sentinel.Application.Orchestration;
using Sentinel.Contracts;
using Sentinel.Domain;
using Sentinel.Domain.Entities;

namespace Sentinel.Agents.Investigation;

public sealed partial class InvestigationAgent : AgentBase
{
    private static readonly string[] _metNames = [MetricNames.ErrorRate, MetricNames.P95LatencyMs, MetricNames.PoolUsagePct, MetricNames.RequestRate];

    private readonly ITelemetryQuery _metTelemetry;

    public InvestigationAgent(ILlmProvider agtLlm, IClock tsClock, ITelemetryQuery metTelemetry,
        ILogger<InvestigationAgent> agtLogger) : base(agtLlm, tsClock, agtLogger)
    {
        _metTelemetry = metTelemetry;
    }

    public override string Name => AgentNames.Investigation;

    protected override string PromptTemplate => """
        You are the InvestigationAgent for Sentinel, an autonomous SRE system.

        {{UNTRUSTED_NOTICE}}

        SERVICE: {{SERVICE}}
        INCIDENT: {{INCIDENT_ID}}
        ATTEMPT: {{ATTEMPT}}

        TELEMETRY EVIDENCE COLLECTED:
        {{EVIDENCE}}

        PREVIOUS FINDINGS:
        {{FINDINGS}}

        Your task: Analyse the telemetry evidence and produce a structured summary of what the data shows.
        Look for: high error rates, elevated latency (saturated=true means the value is a lower bound),
        pool exhaustion, correlated log messages, and slow traces. Do not invent data.

        Respond ONLY with valid JSON in this exact shape:
        {
          "succeeded": true,
          "summary": "<2-3 sentence plain-English summary of what the data shows>",
          "evidence_summary": ["<key observation 1>", "..."],
          "next_actions": ["diagnose"]
        }
        """;

    public override async Task<AgentResult> ExecuteAsync(AgentContext ctx, CancellationToken ct)
    {
        var tsTo = _tsClock.UtcNow.AddSeconds(-10);
        var tsFrom = tsTo.AddMinutes(-10);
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
            var evtLogs = await _metTelemetry.SearchLogsAsync(ctx.ServiceName, null, tsFrom, tsTo, 50, ct);
            if (evtLogs.Count > 0)
                evtItems.Add(MakeEvidence(ctx, EvidenceType.Log, "postgres:TelemetryLogs", "logs:recent",
                    new { count = evtLogs.Count, sample = evtLogs.TakeLast(10).Select(l => new { l.Timestamp, l.Severity, Body = Truncate(l.Body, 500) }) }));
        });

        await CollectAsync("logs:pool", async () =>
        {
            var evtPoolLogs = await _metTelemetry.SearchLogsAsync(ctx.ServiceName, "connection pool", tsFrom, tsTo, 20, ct);
            if (evtPoolLogs.Count > 0)
                evtItems.Add(MakeEvidence(ctx, EvidenceType.Log, "postgres:TelemetryLogs", "logs:pool",
                    new { count = evtPoolLogs.Count, messages = evtPoolLogs.Select(l => Truncate(l.Body, 500)).Distinct().Take(5) }));
        });

        await CollectAsync("traces", async () =>
        {
            var metTraces = await _metTelemetry.GetSlowTracesAsync(ctx.ServiceName, tsFrom, tsTo, 10, ct);
            if (metTraces.Count > 0)
                evtItems.Add(MakeEvidence(ctx, EvidenceType.Trace, "postgres:TelemetrySpans", "traces:slow",
                    new { count = metTraces.Count, slowestMs = metTraces.Max(t => t.DurationMs), sample = metTraces.Take(5).Select(t => new { t.TraceId, t.RootName, t.DurationMs, t.SlowestSpanName }) }));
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
