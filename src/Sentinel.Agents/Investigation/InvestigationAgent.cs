using System.Text.Json;
using Microsoft.Extensions.Logging;
using Sentinel.Contracts;
using Sentinel.Domain;
using Sentinel.Domain.Entities;

namespace Sentinel.Agents.Investigation;

public sealed class InvestigationAgent : AgentBase
{
    private readonly ITelemetryQuery _metTelemetry;

    public InvestigationAgent(ILlmProvider agtLlm, IClock tsClock, ITelemetryQuery metTelemetry,
        ILogger<InvestigationAgent> agtLogger) : base(agtLlm, tsClock, agtLogger)
    {
        _metTelemetry = metTelemetry;
    }

    public override string Name => "InvestigationAgent";

    protected override string PromptTemplate => """
        You are the InvestigationAgent for Sentinel, an autonomous SRE system.

        SERVICE: {{SERVICE}}
        INCIDENT: {{INCIDENT_ID}}
        ATTEMPT: {{ATTEMPT}}

        TELEMETRY EVIDENCE COLLECTED:
        {{EVIDENCE}}

        PREVIOUS FINDINGS:
        {{FINDINGS}}

        Your task: Analyse the telemetry evidence and produce a structured summary of what the data shows.
        Look for: high error rates, elevated latency (note if 'saturated=true' means the value is a lower bound),
        pool exhaustion, correlated log messages, and slow traces.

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
        var tsNow = _tsClock.UtcNow;
        var tsFrom = tsNow.AddMinutes(-10);
        var tsTo = tsNow.AddSeconds(-10);

        var evtItems = new List<EvidenceItem>();

        var metNames = new[] { MetricNames.ErrorRate, MetricNames.P95LatencyMs, MetricNames.PoolUsagePct, MetricNames.RequestRate };
        foreach (var metName in metNames)
        {
            try
            {
                var metSeries = await _metTelemetry.GetMetricSeriesAsync(ctx.ServiceName, metName, tsFrom, tsTo, ct);
                if (metSeries.Count == 0) continue;

                var metLatest = metSeries.Last();
                var metSaturated = metLatest.Labels.TryGetValue("saturated", out var sat) && sat == "true";

                evtItems.Add(MakeEvidence(ctx, EvidenceType.Metric, "prometheus", $"metric:{metName}",
                    new { metric = metName, latestValue = metLatest.Value, saturated = metSaturated, points = metSeries.Count, windowFrom = tsFrom, windowTo = tsTo }));
            }
            catch (TelemetryUnavailableException)
            {
                _agtLogger.LogWarning("Telemetry unavailable for metric {Metric}", metName);
            }
        }

        try
        {
            var metAbsent = await _metTelemetry.GetMetricSeriesAsync(ctx.ServiceName, MetricNames.TrafficAbsent, tsFrom, tsTo, ct);
            var metAllAbsent = metAbsent.Count > 0 && metAbsent.All(p => p.Value >= 1.0);
            if (metAllAbsent)
                evtItems.Add(MakeEvidence(ctx, EvidenceType.Metric, "prometheus", "metric:traffic_absent",
                    new { metric = MetricNames.TrafficAbsent, absent = true, note = "No request traffic detected" }));
        }
        catch (TelemetryUnavailableException) { }

        try
        {
            var evtLogs = await _metTelemetry.SearchLogsAsync(ctx.ServiceName, null, tsFrom, tsTo, 50, ct);
            if (evtLogs.Count > 0)
                evtItems.Add(MakeEvidence(ctx, EvidenceType.Log, "postgres:TelemetryLogs", "logs:recent",
                    new { count = evtLogs.Count, sample = evtLogs.TakeLast(10).Select(l => new { l.Timestamp, l.Severity, l.Body }) }));

            var evtPoolLogs = await _metTelemetry.SearchLogsAsync(ctx.ServiceName, "connection pool", tsFrom, tsTo, 20, ct);
            if (evtPoolLogs.Count > 0)
                evtItems.Add(MakeEvidence(ctx, EvidenceType.Log, "postgres:TelemetryLogs", "logs:pool",
                    new { count = evtPoolLogs.Count, messages = evtPoolLogs.Select(l => l.Body).Distinct().Take(5) }));
        }
        catch (TelemetryUnavailableException) { }

        try
        {
            var metTraces = await _metTelemetry.GetSlowTracesAsync(ctx.ServiceName, tsFrom, tsTo, 10, ct);
            if (metTraces.Count > 0)
                evtItems.Add(MakeEvidence(ctx, EvidenceType.Trace, "postgres:TelemetrySpans", "traces:slow",
                    new { count = metTraces.Count, slowest = metTraces.First().DurationMs, sample = metTraces.Take(5).Select(t => new { t.TraceId, t.RootName, t.DurationMs, t.SlowestSpanName }) }));
        }
        catch (TelemetryUnavailableException) { }

        var ctxEnriched = ctx with { Evidence = [.. ctx.Evidence, .. evtItems] };
        var llmResult = await base.ExecuteAsync(ctxEnriched, ct);

        return new AgentResult(
            AgentName: Name,
            Succeeded: llmResult.Succeeded || evtItems.Count > 0,
            Summary: llmResult.Summary,
            NewEvidence: evtItems,
            Findings: llmResult.Findings,
            NextActions: llmResult.NextActions);
    }
}
