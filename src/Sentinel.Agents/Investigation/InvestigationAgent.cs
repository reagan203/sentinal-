using System.Text.Json;
using Microsoft.Extensions.Logging;
using Sentinel.Contracts;
using Sentinel.Domain;
using Sentinel.Domain.Entities;

namespace Sentinel.Agents.Investigation;

/// <summary>
/// Queries telemetry (error rate, latency, pool usage, logs, traces) and collects raw observations
/// as evidence. Does not form hypotheses — that is the DiagnosisAgent's job.
/// </summary>
public sealed class InvestigationAgent : AgentBase
{
    private readonly ITelemetryQuery _telemetry;

    public InvestigationAgent(ILlmProvider llm, IClock clock, ITelemetryQuery telemetry,
        ILogger<InvestigationAgent> logger) : base(llm, clock, logger)
    {
        _telemetry = telemetry;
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
        var now = Clock.UtcNow;
        var from = now.AddMinutes(-10);
        var to = now.AddSeconds(-10); // freshness: end 10 s before now

        var evidence = new List<EvidenceItem>();

        // Collect metrics
        var metrics = new[] { MetricNames.ErrorRate, MetricNames.P95LatencyMs, MetricNames.PoolUsagePct, MetricNames.RequestRate };
        foreach (var metric in metrics)
        {
            try
            {
                var series = await _telemetry.GetMetricSeriesAsync(ctx.ServiceName, metric, from, to, ct);
                if (series.Count == 0) continue;

                var latest = series.Last();
                var isSaturated = latest.Labels.TryGetValue("saturated", out var sat) && sat == "true";
                var valueStr = isSaturated ? $"≥ {latest.Value:F2}" : $"{latest.Value:F4}";

                evidence.Add(MakeEvidence(ctx, EvidenceType.Metric, "prometheus", $"metric:{metric}",
                    new { metric, latestValue = latest.Value, saturated = isSaturated, points = series.Count, windowFrom = from, windowTo = to }));
            }
            catch (TelemetryUnavailableException)
            {
                Logger.LogWarning("Telemetry unavailable for metric {Metric}", metric);
            }
        }

        // Check traffic absence
        try
        {
            var absent = await _telemetry.GetMetricSeriesAsync(ctx.ServiceName, MetricNames.TrafficAbsent, from, to, ct);
            var allAbsent = absent.Count > 0 && absent.All(p => p.Value >= 1.0);
            if (allAbsent)
                evidence.Add(MakeEvidence(ctx, EvidenceType.Metric, "prometheus", "metric:traffic_absent",
                    new { metric = MetricNames.TrafficAbsent, absent = true, note = "No request traffic detected" }));
        }
        catch (TelemetryUnavailableException) { }

        // Collect logs
        try
        {
            var logs = await _telemetry.SearchLogsAsync(ctx.ServiceName, null, from, to, 50, ct);
            if (logs.Count > 0)
            {
                evidence.Add(MakeEvidence(ctx, EvidenceType.Log, "postgres:TelemetryLogs", "logs:recent",
                    new { count = logs.Count, sample = logs.TakeLast(10).Select(l => new { l.Timestamp, l.Severity, l.Body }) }));
            }

            // Specifically search for pool exhaustion messages
            var poolLogs = await _telemetry.SearchLogsAsync(ctx.ServiceName, "connection pool", from, to, 20, ct);
            if (poolLogs.Count > 0)
            {
                evidence.Add(MakeEvidence(ctx, EvidenceType.Log, "postgres:TelemetryLogs", "logs:pool",
                    new { count = poolLogs.Count, messages = poolLogs.Select(l => l.Body).Distinct().Take(5) }));
            }
        }
        catch (TelemetryUnavailableException) { }

        // Collect slow traces
        try
        {
            var traces = await _telemetry.GetSlowTracesAsync(ctx.ServiceName, from, to, 10, ct);
            if (traces.Count > 0)
            {
                evidence.Add(MakeEvidence(ctx, EvidenceType.Trace, "postgres:TelemetrySpans", "traces:slow",
                    new { count = traces.Count, slowest = traces.First().DurationMs, sample = traces.Take(5).Select(t => new { t.TraceId, t.RootName, t.DurationMs, t.SlowestSpanName }) }));
            }
        }
        catch (TelemetryUnavailableException) { }

        // Build updated context with fresh evidence for the LLM
        var enrichedCtx = ctx with { Evidence = [.. ctx.Evidence, .. evidence] };
        var llmResult = await base.ExecuteAsync(enrichedCtx, ct);

        return new AgentResult(
            AgentName: Name,
            Succeeded: llmResult.Succeeded || evidence.Count > 0,
            Summary: llmResult.Summary,
            NewEvidence: evidence,
            Findings: llmResult.Findings,
            NextActions: llmResult.NextActions);
    }
}
