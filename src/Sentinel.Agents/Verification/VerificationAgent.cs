using System.Text.Json;
using Microsoft.Extensions.Logging;
using Sentinel.Application.Orchestration;
using Sentinel.Contracts;
using Sentinel.Domain;
using Sentinel.Domain.Entities;

namespace Sentinel.Agents.Verification;

public sealed partial class VerificationAgent : AgentBase
{
    public const string VerdictPassed = "Passed";
    public const string VerdictFailed = "Failed";
    public const string VerdictInconclusive = "Inconclusive";

    private static readonly string[] _metNames = [MetricNames.ErrorRate, MetricNames.P95LatencyMs, MetricNames.PoolUsagePct];

    private readonly ITelemetryQuery _metTelemetry;

    public VerificationAgent(ILlmProvider agtLlm, IClock tsClock, ITelemetryQuery metTelemetry,
        ILogger<VerificationAgent> agtLogger) : base(agtLlm, tsClock, agtLogger)
    {
        _metTelemetry = metTelemetry;
    }

    public override string Name => AgentNames.Verification;

    protected override string PromptTemplate => """
        You are the VerificationAgent for Sentinel, an autonomous SRE system.

        {{UNTRUSTED_NOTICE}}

        SERVICE: {{SERVICE}}
        INCIDENT: {{INCIDENT_ID}}
        ATTEMPT: {{ATTEMPT}}

        DURING THE INCIDENT (baseline):
        {{BASELINE}}

        NOW (post-deploy):
        {{POST}}

        PREVIOUS FINDINGS:
        {{FINDINGS}}

        Your task: Determine whether the deployment resolved the incident.
        Recovery requires all of:
        - error_rate below 0.01
        - pool_usage_pct below 70
        - p95_latency_ms below 2000 (a saturated value is a lower bound)
        If post-deploy data is missing, the verdict is Inconclusive.

        Respond ONLY with valid JSON:
        {
          "succeeded": true,
          "summary": "<2-3 sentence description of recovery status>",
          "verdict": "Passed",
          "next_actions": ["resolve"]
        }
        """;

    public override async Task<AgentResult> ExecuteAsync(AgentContext ctx, CancellationToken ct)
    {
        var tsTo = _tsClock.UtcNow.AddSeconds(-10);
        var tsFrom = tsTo.AddMinutes(-5);
        var evtItems = new List<EvidenceItem>();

        foreach (var metName in _metNames)
        {
            try
            {
                var metSeries = await _metTelemetry.GetMetricSeriesAsync(ctx.ServiceName, metName, tsFrom, tsTo, ct);
                if (metSeries.Count == 0) continue;
                evtItems.Add(MakeEvidence(ctx, EvidenceType.Metric, "prometheus", $"post:{metName}", new
                {
                    metric = metName,
                    latestValue = metSeries[^1].Value,
                    averageValue = metSeries.Average(p => p.Value),
                    saturated = metSeries.Any(p => p.Labels.TryGetValue(MetricNames.Labels.Saturated, out var sat) && sat == "true"),
                    points = metSeries.Count,
                }));
            }
            catch (TelemetryUnavailableException ex)
            {
                LogTelemetryUnavailable(_agtLogger, ex, metName);
            }
        }

        var evtBaseline = ctx.Evidence.Where(e => e.Type == EvidenceType.Metric && e.ToolCallId.StartsWith("metric:", StringComparison.Ordinal));
        var llmPrompt = RenderPrompt(ctx, new Dictionary<string, string>
        {
            ["BASELINE"] = Untrusted(SummarizeEvidence(evtBaseline)),
            ["POST"] = Untrusted(SummarizeEvidence(evtItems)),
        });

        return await CompleteAsync(ctx, llmPrompt, evtItems, ct);
    }

    protected override AgentResult BuildResult(JsonElement llmJson, AgentContext ctx)
    {
        var agtVerdict = ReadString(llmJson, "verdict") switch
        {
            { } v when v.Equals(VerdictPassed, StringComparison.OrdinalIgnoreCase) => VerdictPassed,
            { } v when v.Equals(VerdictFailed, StringComparison.OrdinalIgnoreCase) => VerdictFailed,
            _ => VerdictInconclusive,
        };
        var agtSummary = ReadString(llmJson, "summary") ?? $"Verdict {agtVerdict}";
        return new AgentResult(Name, ReadBool(llmJson, "succeeded"), $"{agtVerdict}: {agtSummary}", [], [], ReadStrings(llmJson, "next_actions"));
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "VerificationAgent: telemetry unavailable for {Metric}")]
    private static partial void LogTelemetryUnavailable(ILogger logger, Exception ex, string metric);
}
