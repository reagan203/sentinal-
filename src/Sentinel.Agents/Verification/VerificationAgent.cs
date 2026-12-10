using System.Text.Json;
using Microsoft.Extensions.Logging;
using Sentinel.Contracts;
using Sentinel.Domain;
using Sentinel.Domain.Entities;

namespace Sentinel.Agents.Verification;

/// <summary>
/// Checks post-deploy telemetry to confirm the incident is resolved.
/// Used to summarise recovery for the IncidentResolved event; the actual verdict
/// comes from IDeploymentVerifier.
/// </summary>
public sealed class VerificationAgent : AgentBase
{
    private readonly ITelemetryQuery _telemetry;

    public VerificationAgent(ILlmProvider llm, IClock clock, ITelemetryQuery telemetry,
        ILogger<VerificationAgent> logger) : base(llm, clock, logger)
    {
        _telemetry = telemetry;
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
        var now = Clock.UtcNow;
        var from = now.AddMinutes(-5);
        var to = now.AddSeconds(-10);

        var evidence = new List<EvidenceItem>();

        foreach (var metric in new[] { MetricNames.ErrorRate, MetricNames.P95LatencyMs, MetricNames.PoolUsagePct })
        {
            try
            {
                var series = await _telemetry.GetMetricSeriesAsync(ctx.ServiceName, metric, from, to, ct);
                if (series.Count == 0) continue;
                evidence.Add(MakeEvidence(ctx, EvidenceType.Metric, "prometheus", $"post:{metric}",
                    new { metric, latestValue = series.Last().Value, points = series.Count }));
            }
            catch (TelemetryUnavailableException) { }
        }

        var enriched = ctx with { Evidence = [.. ctx.Evidence, .. evidence] };
        var llmResult = await base.ExecuteAsync(enriched, ct);

        return new AgentResult(Name, llmResult.Succeeded, llmResult.Summary, evidence, llmResult.Findings, llmResult.NextActions);
    }

    protected override string BuildPrompt(AgentContext ctx)
    {
        var base1 = base.BuildPrompt(ctx);
        return base1
            .Replace("{{BASELINE}}", "(baseline from pre-deploy window)")
            .Replace("{{EVIDENCE}}", string.Join("\n", ctx.Evidence.Select(e => $"- {e.Source}: {Truncate(e.Content, 150)}")));
    }
}
