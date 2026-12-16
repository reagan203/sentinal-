using System.Text.Json;
using Microsoft.Extensions.Logging;
using Sentinel.Application.Orchestration;
using Sentinel.Application.Patches;
using Sentinel.Contracts;
using Sentinel.Domain;
using Sentinel.Domain.Entities;

using Sentinel.Agents.Prompts;

namespace Sentinel.Agents.CodeAnalysis;

public sealed class CodeAnalysisAgent : AgentBase
{
    private const int rpoCommitCount = 10;
    private const int rpoFilesShown = 5;
    private const int rpoMessageChars = 200;
    private const int rpoDiffEvidenceChars = 2000;
    private const int rpoDiffPromptChars = 6000;

    private readonly IRepositoryReader _rpoReader;

    public CodeAnalysisAgent(ILlmProvider agtLlm, IClock tsClock, IRepositoryReader rpoReader,
        ILogger<CodeAnalysisAgent> agtLogger) : base(agtLlm, tsClock, agtLogger)
    {
        _rpoReader = rpoReader;
    }

    public override string Name => AgentNames.CodeAnalysis;

    protected override string PromptTemplate => PromptCatalog.For(Name).Text;

    public override async Task<AgentResult> ExecuteAsync(AgentContext ctx, CancellationToken ct)
    {
        var evtItems = new List<EvidenceItem>();

        var rpoCommits = await _rpoReader.GetRecentCommitsAsync(ctx.RepositoryId, rpoCommitCount, ct);
        var rpoCommitsText = rpoCommits.Count == 0
            ? "(none)"
            : string.Join("\n", rpoCommits.Select(c =>
                $"  {ShortSha(c.Sha)} {Truncate(c.Message, rpoMessageChars)} ({c.Author}, {c.CommittedAt:yyyy-MM-dd})\n" +
                $"    Files: {string.Join(", ", c.ChangedFiles.Take(rpoFilesShown))}"));

        evtItems.Add(MakeEvidence(ctx, EvidenceType.Commit, "github", "commits:recent", new
        {
            count = rpoCommits.Count,
            commits = rpoCommits.Select(c => new { c.Sha, Message = Truncate(c.Message, rpoMessageChars), c.Author, c.CommittedAt, c.ChangedFiles }),
        }));

        var rpoSuspicious = rpoCommits.FirstOrDefault(c => c.ChangedFiles.Any(f => PatchPolicy.IsAllowedPath(f, ctx.Project?.AllowedRoots)));
        var rpoDiffText = "(no commit touched the allowed source paths)";
        if (rpoSuspicious is not null)
        {
            rpoDiffText = await _rpoReader.GetCommitDiffAsync(ctx.RepositoryId, rpoSuspicious.Sha, ct);
            evtItems.Add(MakeEvidence(ctx, EvidenceType.Commit, "github", $"diff:{rpoSuspicious.Sha}",
                new { sha = rpoSuspicious.Sha, message = Truncate(rpoSuspicious.Message, rpoMessageChars), diff = Truncate(rpoDiffText, rpoDiffEvidenceChars) }));
        }

        var llmPrompt = RenderPrompt(ctx with { Evidence = [.. ctx.Evidence, .. evtItems] }, new Dictionary<string, string>
        {
            ["COMMITS"] = Untrusted(rpoCommitsText),
            ["DIFF"] = Untrusted(Truncate(rpoDiffText, rpoDiffPromptChars)),
            ["ALLOWED_ROOTS"] = PatchPolicy.Describe(ctx.Project?.AllowedRoots),
        });

        var agtResult = await CompleteAsync(ctx, llmPrompt, evtItems, ct);
        return agtResult.Succeeded ? await RefineLocationAsync(ctx, agtResult, ct) : agtResult;
    }

    private async Task<AgentResult> RefineLocationAsync(AgentContext ctx, AgentResult agtResult, CancellationToken ct)
    {
        var fndIndex = agtResult.Findings.ToList().FindIndex(f => f.Kind == FindingKind.CodeLocation);
        if (fndIndex < 0 || CodeLocation.TryParse(agtResult.Findings[fndIndex].Description) is not { } rpoClaimed) return agtResult;

        RepoFile? rpoFile;
        try
        {
            rpoFile = await _rpoReader.GetFileAsync(ctx.RepositoryId, rpoClaimed.Path, null, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return agtResult;
        }

        if (rpoFile is null || !rpoClaimed.Path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)) return agtResult;
        if (RoslynLocator.Locate(rpoClaimed.Path, rpoFile.Content, rpoClaimed.Method, rpoClaimed.LineStart) is not { } rpoExact) return agtResult;

        var fndList = agtResult.Findings.ToList();
        fndList[fndIndex] = fndList[fndIndex] with { Description = rpoExact.Format() };
        return agtResult with { Findings = fndList };
    }

    protected override AgentResult BuildResult(JsonElement llmJson, AgentContext ctx)
    {
        var agtSummary = ReadString(llmJson, "summary") ?? string.Empty;
        var agtNext = ReadStrings(llmJson, "next_actions");
        if (!ReadBool(llmJson, "succeeded"))
            return new AgentResult(Name, false, agtSummary.Length > 0 ? agtSummary : "Code analysis found no culprit", [], [], agtNext);

        var rpoFile = ReadString(llmJson, "file")?.Trim();
        if (PatchPolicy.WhyPathIsRejected(rpoFile, ctx.Project?.AllowedRoots) is { } rpoWhy)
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
