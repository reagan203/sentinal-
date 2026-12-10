using System.Text.Json;
using Microsoft.Extensions.Logging;
using Sentinel.Application.Orchestration;
using Sentinel.Contracts;
using Sentinel.Domain;

namespace Sentinel.Agents.Diagnosis;

public sealed class DiagnosisAgent : AgentBase
{
    private const int fndMaxHypotheses = 3;

    public DiagnosisAgent(ILlmProvider agtLlm, IClock tsClock, ILogger<DiagnosisAgent> agtLogger)
        : base(agtLlm, tsClock, agtLogger) { }

    public override string Name => AgentNames.Diagnosis;

    protected override string PromptTemplate => """
        You are the DiagnosisAgent for Sentinel, an autonomous SRE system.

        {{UNTRUSTED_NOTICE}}

        SERVICE: {{SERVICE}}
        INCIDENT: {{INCIDENT_ID}}
        ATTEMPT: {{ATTEMPT}}

        EVIDENCE:
        {{EVIDENCE}}

        PREVIOUS FINDINGS:
        {{FINDINGS}}

        Your task: Rank the most likely root causes given the evidence. Produce 1-3 hypotheses, each with:
        - A clear description
        - Confidence between 0.0 and 1.0
        - A disproof condition (what would rule it out)

        Rules:
        - If p95_latency_ms has saturated=true, write "p95 >= X ms" not "p95 = X ms"
        - Focus on what the evidence directly supports; do not invent data

        Respond ONLY with valid JSON:
        {
          "succeeded": true,
          "summary": "<1-2 sentence summary of the most likely cause>",
          "hypotheses": [
            {
              "description": "<clear description of this hypothesis>",
              "confidence": 0.0,
              "disproof": "<what observation would rule this out>"
            }
          ],
          "next_actions": ["analyze_code"]
        }
        """;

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
