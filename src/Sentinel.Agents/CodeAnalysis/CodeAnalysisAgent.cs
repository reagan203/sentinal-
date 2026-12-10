using System.Text.Json;
using Microsoft.Extensions.Logging;
using Sentinel.Application.Orchestration;
using Sentinel.Application.Patches;
using Sentinel.Contracts;
using Sentinel.Domain;
using Sentinel.Domain.Entities;

namespace Sentinel.Agents.CodeAnalysis;

public sealed class CodeAnalysisAgent : AgentBase
{
    private const int rpoCommitCount = 10;

    private readonly IRepositoryReader _rpoReader;

    public CodeAnalysisAgent(ILlmProvider agtLlm, IClock tsClock, IRepositoryReader rpoReader,
        ILogger<CodeAnalysisAgent> agtLogger) : base(agtLlm, tsClock, agtLogger)
    {
        _rpoReader = rpoReader;
    }

    public override string Name => AgentNames.CodeAnalysis;

    protected override string PromptTemplate => """
        You are the CodeAnalysisAgent for Sentinel, an autonomous SRE system.

        {{UNTRUSTED_NOTICE}}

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
        - Only suggest files under {{ALLOWED_ROOTS}}
        - Be specific: repository-relative file path, method name, line range

        Respond ONLY with valid JSON:
        {
          "succeeded": true,
          "summary": "<1-2 sentence description of the root cause and where it is>",
          "file": "<repository-relative path>",
          "method": "<method name>",
          "line_start": 1,
          "line_end": 1,
          "introducing_commit": "<sha>",
          "root_cause_description": "<detailed explanation>",
          "confidence": 0.0,
          "next_actions": ["remediate"]
        }
        """;

    public override async Task<AgentResult> ExecuteAsync(AgentContext ctx, CancellationToken ct)
    {
        var evtItems = new List<EvidenceItem>();

        var rpoCommits = await _rpoReader.GetRecentCommitsAsync(ctx.RepositoryId, rpoCommitCount, ct);
        var rpoCommitsText = rpoCommits.Count == 0
            ? "(none)"
            : string.Join("\n", rpoCommits.Select(c =>
                $"  {ShortSha(c.Sha)} {Truncate(c.Message, 200)} ({c.Author}, {c.CommittedAt:yyyy-MM-dd})\n" +
                $"    Files: {string.Join(", ", c.ChangedFiles.Take(5))}"));

        evtItems.Add(MakeEvidence(ctx, EvidenceType.Commit, "github", "commits:recent", new
        {
            count = rpoCommits.Count,
            commits = rpoCommits.Select(c => new { c.Sha, Message = Truncate(c.Message, 200), c.Author, c.CommittedAt, c.ChangedFiles }),
        }));

        var rpoSuspicious = rpoCommits.FirstOrDefault(c => c.ChangedFiles.Any(PatchPolicy.IsAllowedPath));
        var rpoDiffText = "(no commit touched the allowed source paths)";
        if (rpoSuspicious is not null)
        {
            rpoDiffText = await _rpoReader.GetCommitDiffAsync(ctx.RepositoryId, rpoSuspicious.Sha, ct);
            evtItems.Add(MakeEvidence(ctx, EvidenceType.Commit, "github", $"diff:{rpoSuspicious.Sha}",
                new { sha = rpoSuspicious.Sha, message = Truncate(rpoSuspicious.Message, 200), diff = Truncate(rpoDiffText, 2000) }));
        }

        var llmPrompt = RenderPrompt(ctx with { Evidence = [.. ctx.Evidence, .. evtItems] }, new Dictionary<string, string>
        {
            ["COMMITS"] = Untrusted(rpoCommitsText),
            ["DIFF"] = Untrusted(Truncate(rpoDiffText, 6000)),
            ["ALLOWED_ROOTS"] = string.Join(" or ", PatchPolicy.AllowedRoots.Select(r => r + "**")),
        });

        return await CompleteAsync(ctx, llmPrompt, evtItems, ct);
    }

    protected override AgentResult BuildResult(JsonElement llmJson, AgentContext ctx)
    {
        var agtSummary = ReadString(llmJson, "summary") ?? string.Empty;
        var agtNext = ReadStrings(llmJson, "next_actions");
        if (!ReadBool(llmJson, "succeeded"))
            return new AgentResult(Name, false, agtSummary.Length > 0 ? agtSummary : "Code analysis found no culprit", [], [], agtNext);

        var rpoFile = ReadString(llmJson, "file")?.Trim();
        if (PatchPolicy.WhyPathIsRejected(rpoFile) is { } rpoWhy)
            return new AgentResult(Name, false, $"Code location '{rpoFile}' rejected: {rpoWhy}", [], [], agtNext);

        var rpoStart = ReadInt(llmJson, "line_start") ?? 0;
        var rpoEnd = ReadInt(llmJson, "line_end") ?? rpoStart;
        if (rpoStart < 1 || rpoEnd < rpoStart)
            (rpoStart, rpoEnd) = (0, 0);

        var rpoMethod = (ReadString(llmJson, "method") ?? string.Empty).Replace("\n", " ", StringComparison.Ordinal).Trim();
        var rpoCommit = ReadString(llmJson, "introducing_commit");
        var fndConf = ReadConfidence(llmJson, "confidence", 0.8m);
        var fndRoot = ReadString(llmJson, "root_cause_description") ?? agtSummary;
        if (!string.IsNullOrWhiteSpace(rpoCommit))
            fndRoot = $"{fndRoot} (introduced in {ShortSha(rpoCommit.Trim())})";

        var evtIds = ctx.Evidence.Select(e => e.Id).ToList();
        var fndList = new List<AgentFinding>
        {
            new(FindingKind.RootCause, string.IsNullOrWhiteSpace(fndRoot) ? "Root cause located" : fndRoot, fndConf, evtIds, null),
            new(FindingKind.CodeLocation, new CodeLocation(rpoFile!, rpoMethod, rpoStart, rpoEnd).Format(), fndConf, evtIds, null),
        };

        return new AgentResult(Name, true, agtSummary.Length > 0 ? agtSummary : fndRoot, [], fndList, agtNext);
    }

    private static string ShortSha(string rpoSha) => rpoSha.Length <= 8 ? rpoSha : rpoSha[..8];
}
