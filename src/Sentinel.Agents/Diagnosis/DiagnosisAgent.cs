using System.Text.Json;
using Microsoft.Extensions.Logging;
using Sentinel.Contracts;
using Sentinel.Domain;
using Sentinel.Domain.Entities;

namespace Sentinel.Agents.Diagnosis;

/// <summary>
/// Forms ranked hypotheses from the evidence collected by InvestigationAgent.
/// Produces FindingKind.Hypothesis items with disproof conditions.
/// </summary>
public sealed class DiagnosisAgent : AgentBase
{
    public DiagnosisAgent(ILlmProvider llm, IClock clock, ILogger<DiagnosisAgent> logger)
        : base(llm, clock, logger) { }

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
        - If p95_latency_ms has saturated=true, write "p95 ≥ X ms" not "p95 = X ms"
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

    protected override AgentResult BuildResult(JsonElement json, LlmResponse response, AgentContext ctx)
    {
        var succeeded = json.TryGetProperty("succeeded", out var s) && s.GetBoolean();
        var summary = json.TryGetProperty("summary", out var sum) ? sum.GetString() ?? Name : Name;
        var nextActions = json.TryGetProperty("next_actions", out var na)
            ? na.EnumerateArray().Select(x => x.GetString() ?? string.Empty).ToList()
            : new List<string>();

        var findings = new List<AgentFinding>();
        if (json.TryGetProperty("hypotheses", out var hyps))
        {
            foreach (var hyp in hyps.EnumerateArray())
            {
                var description = hyp.TryGetProperty("description", out var d) ? d.GetString() ?? string.Empty : string.Empty;
                var confidence = hyp.TryGetProperty("confidence", out var c) ? (decimal)c.GetDouble() : 0.5m;
                var disproof = hyp.TryGetProperty("disproof", out var dp) ? dp.GetString() : null;

                findings.Add(new AgentFinding(
                    Kind: FindingKind.Hypothesis,
                    Description: description,
                    Confidence: confidence,
                    EvidenceIds: ctx.Evidence.Select(e => e.Id).ToList(),
                    Disproof: disproof));
            }
        }

        // If no hypotheses found but LLM succeeded, we can't diagnose → return failure
        if (findings.Count == 0 && succeeded)
            succeeded = false;

        return new AgentResult(Name, succeeded, summary, [], findings, nextActions);
    }
}
