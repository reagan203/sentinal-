using System.Text.Json;
using Microsoft.Extensions.Logging;
using Sentinel.Application.Orchestration;
using Sentinel.Contracts;
using Sentinel.Domain;

using Sentinel.Agents.Prompts;

namespace Sentinel.Agents.Diagnosis;

public sealed class DiagnosisAgent : AgentBase
{
    private const int fndMaxHypotheses = 3;

    public DiagnosisAgent(ILlmProvider agtLlm, IClock tsClock, ILogger<DiagnosisAgent> agtLogger)
        : base(agtLlm, tsClock, agtLogger) { }

    public override string Name => AgentNames.Diagnosis;

    protected override string PromptTemplate => PromptCatalog.For(Name).Text;

    protected override AgentResult BuildResult(JsonElement llmJson, AgentContext ctx)
    {
        var evtIds = ctx.Evidence.Select(e => e.Id).ToList();
        var fndList = new List<AgentFinding>();

        if (llmJson.TryGetProperty("hypotheses", out var llmHyps) && llmHyps.ValueKind == JsonValueKind.Array)
        {
            foreach (var llmHyp in llmHyps.EnumerateArray().Where(h => h.ValueKind == JsonValueKind.Object))
            {
                var fndDesc = ReadString(llmHyp, "description");
                if (string.IsNullOrWhiteSpace(fndDesc)) continue;
                fndList.Add(new AgentFinding(FindingKind.Hypothesis, fndDesc.Trim(), ReadConfidence(llmHyp, "confidence", 0.5m),
                    evtIds, ReadString(llmHyp, "disproof")));
            }
        }

        var fndRanked = fndList.OrderByDescending(f => f.Confidence).Take(fndMaxHypotheses).ToList();
        var agtSucceeded = ReadBool(llmJson, "succeeded") && fndRanked.Count > 0;
        var agtSummary = ReadString(llmJson, "summary")
            ?? (fndRanked.Count > 0 ? fndRanked[0].Description : "No hypotheses produced");

        return new AgentResult(Name, agtSucceeded, agtSummary, [], fndRanked, ReadStrings(llmJson, "next_actions"));
    }
}
