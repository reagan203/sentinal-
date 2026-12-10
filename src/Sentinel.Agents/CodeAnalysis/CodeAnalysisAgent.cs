using System.Text.Json;
using Microsoft.Extensions.Logging;
using Sentinel.Contracts;
using Sentinel.Domain;
using Sentinel.Domain.Entities;

namespace Sentinel.Agents.CodeAnalysis;

/// <summary>
/// Reads recent commits and diffs to identify the faulty file, method, and introducing commit.
/// Produces FindingKind.RootCause and FindingKind.CodeLocation items.
/// </summary>
public sealed class CodeAnalysisAgent : AgentBase
{
    private readonly IRepositoryReader _repo;

    public CodeAnalysisAgent(ILlmProvider llm, IClock clock, IRepositoryReader repo,
        ILogger<CodeAnalysisAgent> logger) : base(llm, clock, logger)
    {
        _repo = repo;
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
        var evidence = new List<EvidenceItem>();

        // Fetch recent commits
        var commits = await _repo.GetRecentCommitsAsync(ctx.RepositoryId, 10, ct);
        var commitsText = string.Join("\n", commits.Select(c =>
            $"  {c.Sha[..8]} {c.Message} ({c.Author}, {c.CommittedAt:yyyy-MM-dd})\n" +
            $"    Files: {string.Join(", ", c.ChangedFiles.Take(5))}"));

        evidence.Add(MakeEvidence(ctx, EvidenceType.Commit, "github", "commits:recent",
            new { count = commits.Count, commits = commits.Select(c => new { c.Sha, c.Message, c.Author, c.CommittedAt, c.ChangedFiles }) }));

        // Fetch diff of the most recent commit touching PaymentsApi
        var suspiciousCommit = commits.FirstOrDefault(c => c.ChangedFiles.Any(f => f.Contains("PaymentsApi")));
        var diffText = "(no relevant commit found)";
        if (suspiciousCommit is not null)
        {
            diffText = await _repo.GetCommitDiffAsync(ctx.RepositoryId, suspiciousCommit.Sha, ct);
            evidence.Add(MakeEvidence(ctx, EvidenceType.Commit, "github", $"diff:{suspiciousCommit.Sha}",
                new { sha = suspiciousCommit.Sha, message = suspiciousCommit.Message, diff = Truncate(diffText, 2000) }));
        }

        // Build the prompt with injected code context
        var prompt = BuildPrompt(ctx with { Evidence = [.. ctx.Evidence, .. evidence] })
            .Replace("{{COMMITS}}", commitsText.Length > 0 ? commitsText : "(none)")
            .Replace("{{DIFF}}", Truncate(diffText, 3000));

        var request = new LlmRequest(Name, prompt);
        LlmResponse response;
        try
        {
            response = await Llm.CompleteAsync(request, ct);
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Agent {Name} LLM call failed", Name);
            return new AgentResult(Name, false, $"LLM call failed: {ex.Message}", evidence, [], []);
        }

        var llmResult = ParseResponse(response, ctx);
        return new AgentResult(Name, llmResult.Succeeded, llmResult.Summary, evidence, llmResult.Findings, llmResult.NextActions);
    }

    protected override string BuildPrompt(AgentContext ctx)
    {
        var base1 = base.BuildPrompt(ctx);
        // Placeholders for commits/diff are filled in ExecuteAsync
        return base1.Replace("{{COMMITS}}", "(injected)").Replace("{{DIFF}}", "(injected)");
    }

    protected override AgentResult BuildResult(JsonElement json, LlmResponse response, AgentContext ctx)
    {
        var succeeded = json.TryGetProperty("succeeded", out var s) && s.GetBoolean();
        var summary = json.TryGetProperty("summary", out var sum) ? sum.GetString() ?? string.Empty : string.Empty;
        var nextActions = json.TryGetProperty("next_actions", out var na)
            ? na.EnumerateArray().Select(x => x.GetString() ?? string.Empty).ToList()
            : new List<string>();

        var findings = new List<AgentFinding>();

        if (succeeded)
        {
            var rootCause = json.TryGetProperty("root_cause_description", out var rc) ? rc.GetString() ?? summary : summary;
            var confidence = json.TryGetProperty("confidence", out var c) ? (decimal)c.GetDouble() : 0.8m;
            var file = json.TryGetProperty("file", out var f) ? f.GetString() ?? string.Empty : string.Empty;
            var method = json.TryGetProperty("method", out var m) ? m.GetString() ?? string.Empty : string.Empty;
            var lineStart = json.TryGetProperty("line_start", out var ls) ? ls.GetInt32() : 0;
            var lineEnd = json.TryGetProperty("line_end", out var le) ? le.GetInt32() : 0;

            findings.Add(new AgentFinding(FindingKind.RootCause, rootCause, confidence, ctx.Evidence.Select(e => e.Id).ToList(), null));
            findings.Add(new AgentFinding(FindingKind.CodeLocation,
                $"{file}:{method} lines {lineStart}-{lineEnd}", confidence,
                ctx.Evidence.Select(e => e.Id).ToList(), null));
        }

        return new AgentResult(Name, succeeded, summary, [], findings, nextActions);
    }
}
