using System.Text.Json;
using Microsoft.Extensions.Logging;
using Sentinel.Contracts;
using Sentinel.Domain;
using Sentinel.Domain.Entities;

namespace Sentinel.Agents.CodeAnalysis;

public sealed class CodeAnalysisAgent : AgentBase
{
    private readonly IRepositoryReader _rpoReader;

    public CodeAnalysisAgent(ILlmProvider agtLlm, IClock tsClock, IRepositoryReader rpoReader,
        ILogger<CodeAnalysisAgent> agtLogger) : base(agtLlm, tsClock, agtLogger)
    {
        _rpoReader = rpoReader;
    }

    public override string Name => "CodeAnalysisAgent";

    protected override string PromptTemplate => """
        You are the CodeAnalysisAgent for Sentinel, an autonomous SRE system.

        SERVICE: {{SERVICE}}
        INCIDENT: {{INCIDENT_ID}}
        ATTEMPT: {{ATTEMPT}}

        EVIDENCE (telemetry + logs):
        {{EVIDENCE}}

        HYPOTHESES FROM DIAGNOSIS:
        {{FINDINGS}}

        RECENT COMMITS:
        {{COMMITS}}

        COMMIT DIFF (most suspicious commit):
        {{DIFF}}

        Your task: Identify the exact file, method, and line range that introduced the problem.
        Match what the commit diff changed against the hypotheses.

        Rules:
        - Only suggest files under demo/PaymentsApi/src/** or demo/PaymentsApi/tests/**
        - Be specific: file path, method name, line range

        Respond ONLY with valid JSON:
        {
          "succeeded": true,
          "summary": "<1-2 sentence description of the root cause and where it is>",
          "file": "demo/PaymentsApi/src/...",
          "method": "<method name>",
          "line_start": 0,
          "line_end": 0,
          "introducing_commit": "<sha>",
          "root_cause_description": "<detailed explanation>",
          "confidence": 0.0,
          "next_actions": ["remediate"]
        }
        """;

    public override async Task<AgentResult> ExecuteAsync(AgentContext ctx, CancellationToken ct)
    {
        var evtItems = new List<EvidenceItem>();

        var rpoCommits = await _rpoReader.GetRecentCommitsAsync(ctx.RepositoryId, 10, ct);
        var rpoCommitsText = string.Join("\n", rpoCommits.Select(c =>
            $"  {c.Sha[..8]} {c.Message} ({c.Author}, {c.CommittedAt:yyyy-MM-dd})\n" +
            $"    Files: {string.Join(", ", c.ChangedFiles.Take(5))}"));

        evtItems.Add(MakeEvidence(ctx, EvidenceType.Commit, "github", "commits:recent",
            new { count = rpoCommits.Count, commits = rpoCommits.Select(c => new { c.Sha, c.Message, c.Author, c.CommittedAt, c.ChangedFiles }) }));

        var rpoSuspiciousCommit = rpoCommits.FirstOrDefault(c => c.ChangedFiles.Any(f => f.Contains("PaymentsApi")));
        var rpoDiffText = "(no relevant commit found)";
        if (rpoSuspiciousCommit is not null)
        {
            rpoDiffText = await _rpoReader.GetCommitDiffAsync(ctx.RepositoryId, rpoSuspiciousCommit.Sha, ct);
            evtItems.Add(MakeEvidence(ctx, EvidenceType.Commit, "github", $"diff:{rpoSuspiciousCommit.Sha}",
                new { sha = rpoSuspiciousCommit.Sha, message = rpoSuspiciousCommit.Message, diff = Truncate(rpoDiffText, 2000) }));
        }

        var llmPrompt = BuildPrompt(ctx with { Evidence = [.. ctx.Evidence, .. evtItems] })
            .Replace("{{COMMITS}}", rpoCommitsText.Length > 0 ? rpoCommitsText : "(none)")
            .Replace("{{DIFF}}", Truncate(rpoDiffText, 3000));

        var llmReq = new LlmRequest(Name, llmPrompt);
        LlmResponse llmResp;
        try
        {
            llmResp = await _agtLlm.CompleteAsync(llmReq, ct);
        }
        catch (Exception ex)
        {
            _agtLogger.LogWarning(ex, "Agent {Name} LLM call failed", Name);
            return new AgentResult(Name, false, $"LLM call failed: {ex.Message}", evtItems, [], []);
        }

        var llmResult = ParseResponse(llmResp, ctx);
        return new AgentResult(Name, llmResult.Succeeded, llmResult.Summary, evtItems, llmResult.Findings, llmResult.NextActions);
    }

    protected override string BuildPrompt(AgentContext ctx)
    {
        var llmBase = base.BuildPrompt(ctx);
        return llmBase.Replace("{{COMMITS}}", "(injected)").Replace("{{DIFF}}", "(injected)");
    }

    protected override AgentResult BuildResult(JsonElement llmJson, LlmResponse llmResp, AgentContext ctx)
    {
        var agtSucceeded = llmJson.TryGetProperty("succeeded", out var s) && s.GetBoolean();
        var agtSummary = llmJson.TryGetProperty("summary", out var sum) ? sum.GetString() ?? string.Empty : string.Empty;
        var agtNextActions = llmJson.TryGetProperty("next_actions", out var na)
            ? na.EnumerateArray().Select(x => x.GetString() ?? string.Empty).ToList()
            : new List<string>();

        var fndList = new List<AgentFinding>();

        if (agtSucceeded)
        {
            var fndRootCause = llmJson.TryGetProperty("root_cause_description", out var rc) ? rc.GetString() ?? agtSummary : agtSummary;
            var fndConf = llmJson.TryGetProperty("confidence", out var c) ? (decimal)c.GetDouble() : 0.8m;
            var rpoFile = llmJson.TryGetProperty("file", out var f) ? f.GetString() ?? string.Empty : string.Empty;
            var rpoMethod = llmJson.TryGetProperty("method", out var m) ? m.GetString() ?? string.Empty : string.Empty;
            var rpoLineStart = llmJson.TryGetProperty("line_start", out var ls) ? ls.GetInt32() : 0;
            var rpoLineEnd = llmJson.TryGetProperty("line_end", out var le) ? le.GetInt32() : 0;

            fndList.Add(new AgentFinding(FindingKind.RootCause, fndRootCause, fndConf, ctx.Evidence.Select(e => e.Id).ToList(), null));
            fndList.Add(new AgentFinding(FindingKind.CodeLocation,
                $"{rpoFile}:{rpoMethod} lines {rpoLineStart}-{rpoLineEnd}", fndConf,
                ctx.Evidence.Select(e => e.Id).ToList(), null));
        }

        return new AgentResult(Name, agtSucceeded, agtSummary, [], fndList, agtNextActions);
    }
}
