using System.Text.Json;
using Microsoft.Extensions.Logging;
using Sentinel.Contracts;
using Sentinel.Domain;
using Sentinel.Domain.Entities;

namespace Sentinel.Agents.Diagnosis;

public sealed class DiagnosisAgent : AgentBase
{
    public DiagnosisAgent(ILlmProvider agtLlm, IClock tsClock, ILogger<DiagnosisAgent> agtLogger)
        : base(agtLlm, tsClock, agtLogger) { }

    public override string Name => "DiagnosisAgent";

    protected override string PromptTemplate => """
        You are the DiagnosisAgent for Sentinel, an autonomous SRE system.

        SERVICE: {{SERVICE}}
        INCIDENT: {{INCIDENT_ID}}
        ATTEMPT: {{ATTEMPT}}

        EVIDENCE:
        {{EVIDENCE}}

        PREVIOUS FINDINGS:
        {{FINDINGS}}

        Your task: Rank the most likely root causes given the evidence. Produce 1-3 hypotheses, each with:
        - A clear description
        - Confidence 0.0-1.0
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
              "kind": "Hypothesis",
              "description": "<clear description of this hypothesis>",
              "confidence": 0.0,
              "disproof": "<what observation would rule this out>"
            }
          ],
          "next_actions": ["analyze_code"]
        }
        """;

    protected override AgentResult BuildResult(JsonElement llmJson, LlmResponse llmResp, AgentContext ctx)
    {
        var agtSucceeded = llmJson.TryGetProperty("succeeded", out var s) && s.GetBoolean();
        var agtSummary = llmJson.TryGetProperty("summary", out var sum) ? sum.GetString() ?? Name : Name;
        var agtNextActions = llmJson.TryGetProperty("next_actions", out var na)
            ? na.EnumerateArray().Select(x => x.GetString() ?? string.Empty).ToList()
            : new List<string>();

        var fndList = new List<AgentFinding>();
        if (llmJson.TryGetProperty("hypotheses", out var llmHyps))
        {
            foreach (var llmHyp in llmHyps.EnumerateArray())
            {
                var fndDesc = llmHyp.TryGetProperty("description", out var d) ? d.GetString() ?? string.Empty : string.Empty;
                var fndConf = llmHyp.TryGetProperty("confidence", out var c) ? (decimal)c.GetDouble() : 0.5m;
                var fndDisproof = llmHyp.TryGetProperty("disproof", out var dp) ? dp.GetString() : null;

                fndList.Add(new AgentFinding(
                    Kind: FindingKind.Hypothesis,
                    Description: fndDesc,
                    Confidence: fndConf,
                    EvidenceIds: ctx.Evidence.Select(e => e.Id).ToList(),
                    Disproof: fndDisproof));
            }
        }

        if (fndList.Count == 0 && agtSucceeded)
            agtSucceeded = false;

        return new AgentResult(Name, agtSucceeded, agtSummary, [], fndList, agtNextActions);
    }
}
