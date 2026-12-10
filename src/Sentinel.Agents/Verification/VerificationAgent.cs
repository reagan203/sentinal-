using System.Text.Json;
using Microsoft.Extensions.Logging;
using Sentinel.Contracts;
using Sentinel.Domain;
using Sentinel.Domain.Entities;

namespace Sentinel.Agents.Verification;

public sealed class VerificationAgent : AgentBase
{
    private readonly ITelemetryQuery _metTelemetry;

    public VerificationAgent(ILlmProvider agtLlm, IClock tsClock, ITelemetryQuery metTelemetry,
        ILogger<VerificationAgent> agtLogger) : base(agtLlm, tsClock, agtLogger)
    {
        _metTelemetry = metTelemetry;
    }

    public override string Name => "VerificationAgent";

    protected override string PromptTemplate => """
        You are the VerificationAgent for Sentinel, an autonomous SRE system.

        SERVICE: {{SERVICE}}
        INCIDENT: {{INCIDENT_ID}}
        ATTEMPT: {{ATTEMPT}}

        PRE-DEPLOY BASELINE:
        {{BASELINE}}

        POST-DEPLOY METRICS:
        {{EVIDENCE}}

        PREVIOUS FINDINGS:
        {{FINDINGS}}

        Your task: Determine whether the deployment resolved the incident.
        Compare current metrics to baseline. Recovery requires all three signals to improve:
        - error_rate below 0.01
        - pool_usage_pct below 70%
        - p95_latency_ms below 2000ms (if not saturated)

        Respond ONLY with valid JSON:
        {
          "succeeded": true,
          "summary": "<2-3 sentence description of recovery status>",
          "verdict": "Passed" | "Failed" | "Inconclusive",
          "next_actions": ["resolve"] | ["rollback"]
        }
        """;

    public override async Task<AgentResult> ExecuteAsync(AgentContext ctx, CancellationToken ct)
    {
        var tsNow = _tsClock.UtcNow;
        var tsFrom = tsNow.AddMinutes(-5);
        var tsTo = tsNow.AddSeconds(-10);

        var evtItems = new List<EvidenceItem>();

        foreach (var metName in new[] { MetricNames.ErrorRate, MetricNames.P95LatencyMs, MetricNames.PoolUsagePct })
        {
            try
            {
                var metSeries = await _metTelemetry.GetMetricSeriesAsync(ctx.ServiceName, metName, tsFrom, tsTo, ct);
                if (metSeries.Count == 0) continue;
                evtItems.Add(MakeEvidence(ctx, EvidenceType.Metric, "prometheus", $"post:{metName}",
                    new { metric = metName, latestValue = metSeries.Last().Value, points = metSeries.Count }));
            }
            catch (TelemetryUnavailableException) { }
        }

        var ctxEnriched = ctx with { Evidence = [.. ctx.Evidence, .. evtItems] };
        var llmResult = await base.ExecuteAsync(ctxEnriched, ct);

        return new AgentResult(Name, llmResult.Succeeded, llmResult.Summary, evtItems, llmResult.Findings, llmResult.NextActions);
    }

    protected override string BuildPrompt(AgentContext ctx)
    {
        var llmBase = base.BuildPrompt(ctx);
        return llmBase
            .Replace("{{BASELINE}}", "(baseline from pre-deploy window)")
            .Replace("{{EVIDENCE}}", string.Join("\n", ctx.Evidence.Select(e => $"- {e.Source}: {Truncate(e.Content, 150)}")));
    }
}
