using System.Text.Json;
using Microsoft.Extensions.Logging;
using Sentinel.Application.Orchestration;
using Sentinel.Contracts;
using Sentinel.Domain;
using Sentinel.Domain.Entities;

using Sentinel.Agents.Prompts;

namespace Sentinel.Agents.Verification;

public sealed partial class VerificationAgent : AgentBase
{
    public const string VerdictPassed = "Passed";
    public const string VerdictFailed = "Failed";
    public const string VerdictInconclusive = "Inconclusive";

    private static readonly TimeSpan durIngestLag = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan durLookBack = TimeSpan.FromMinutes(5);
    private static readonly string[] _metNames = [MetricNames.ErrorRate, MetricNames.P95LatencyMs, MetricNames.PoolUsagePct];

    private readonly ITelemetryQuery _metTelemetry;

    public VerificationAgent(ILlmProvider agtLlm, IClock tsClock, ITelemetryQuery metTelemetry,
        ILogger<VerificationAgent> agtLogger) : base(agtLlm, tsClock, agtLogger)
    {
        _metTelemetry = metTelemetry;
    }

    public override string Name => AgentNames.Verification;

    protected override string PromptTemplate => PromptCatalog.For(Name).Text;

    public override async Task<AgentResult> ExecuteAsync(AgentContext ctx, CancellationToken ct)
    {
        var tsTo = _tsClock.UtcNow - durIngestLag;
        var tsFrom = tsTo - durLookBack;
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
