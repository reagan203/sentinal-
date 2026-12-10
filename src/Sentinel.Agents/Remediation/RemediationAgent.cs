using System.Text.Json;
using Microsoft.Extensions.Logging;
using Sentinel.Application.Orchestration;
using Sentinel.Application.Patches;
using Sentinel.Contracts;
using Sentinel.Domain;
using Sentinel.Domain.Entities;

namespace Sentinel.Agents.Remediation;

public sealed partial class RemediationAgent : AgentBase
{
    private const int rpoFileLimit = 12_000;
    private const int evtFeedbackLimit = 6;

    private readonly IRepositoryReader _rpoReader;

    public RemediationAgent(ILlmProvider agtLlm, IClock tsClock, IRepositoryReader rpoReader,
        ILogger<RemediationAgent> agtLogger) : base(agtLlm, tsClock, agtLogger)
    {
        _rpoReader = rpoReader;
    }

    public override string Name => AgentNames.Remediation;

    protected override string PromptTemplate => """
        You are the RemediationAgent for Sentinel, an autonomous SRE system.

        {{UNTRUSTED_NOTICE}}

        SERVICE: {{SERVICE}}
        INCIDENT: {{INCIDENT_ID}}
        ATTEMPT: {{ATTEMPT}}

        ROOT CAUSE AND CODE LOCATION:
        {{FINDINGS}}

        FILE CONTENT ({{FILE_PATH}}):
        {{FILE_CONTENT}}

        EVIDENCE:
        {{EVIDENCE}}

        FEEDBACK ON EARLIER ATTEMPTS (sandbox failures, CI failures, reviewer rejections; do not repeat a rejected diff):
        {{FEEDBACK}}

        Your task: Generate a minimal unified diff (git diff format) that fixes the root cause.

        STRICT RULES:
        1. Only touch files under {{ALLOWED_ROOTS}}
        2. Never touch *.csproj, *.props, *.targets, *.sln, packages.lock.json, NuGet.Config, global.json
        3. Change at most {{MAX_LINES}} lines in total
        4. Never add symlinks, submodules, renames, mode changes or binary patches
        5. Never use '..' or absolute paths
        6. Every hunk header must match the exact number of lines in the hunk

        Respond ONLY with valid JSON:
        {
          "succeeded": true,
          "summary": "<1-2 sentence description of what the fix does>",
          "diff": "<the complete unified diff in git diff format>",
          "explanation": "<why this fixes the root cause>",
          "risks": "<any risks or caveats>",
          "next_actions": ["validate"]
        }
        """;

    public override async Task<AgentResult> ExecuteAsync(AgentContext ctx, CancellationToken ct)
    {
        var rpoLocation = ctx.PreviousFindings
            .Where(f => f.Kind == FindingKind.CodeLocation)
            .Select(f => CodeLocation.TryParse(f.Description))
            .LastOrDefault(l => l is not null);

        if (rpoLocation is null)
            return Fail("No code location finding to fix");
        if (PatchPolicy.WhyPathIsRejected(rpoLocation.Path) is { } rpoWhy)
            return Fail($"Code location '{rpoLocation.Path}' rejected: {rpoWhy}");

        var rpoFile = await _rpoReader.GetFileAsync(ctx.RepositoryId, rpoLocation.Path, null, ct);
        if (rpoFile is null)
            return Fail($"File {rpoLocation.Path} does not exist in the repository");

        var evtItems = new List<EvidenceItem>
        {
            MakeEvidence(ctx, EvidenceType.CodeRef, "github", $"file:{rpoLocation.Path}", new
            {
                path = rpoLocation.Path,
                blobSha = rpoFile.BlobSha,
                lineCount = rpoFile.Content.Split('\n').Length,
                method = rpoLocation.Method,
                lineStart = rpoLocation.LineStart,
                lineEnd = rpoLocation.LineEnd,
            }),
        };

        var evtFeedback = ctx.Evidence
            .Where(e => EvidenceSources.Feedback.Contains(e.Source))
            .OrderByDescending(e => e.ObservedAt)
            .Take(evtFeedbackLimit)
            .Select(e => $"- [{e.Source}] {Truncate(e.Content, 4000)}")
            .ToList();

        var llmPrompt = RenderPrompt(ctx with { Evidence = [.. ctx.Evidence, .. evtItems] }, new Dictionary<string, string>
        {
            ["FILE_PATH"] = rpoLocation.Path,
            ["FILE_CONTENT"] = Untrusted(Truncate(rpoFile.Content, rpoFileLimit)),
            ["FEEDBACK"] = Untrusted(evtFeedback.Count == 0 ? "(none: this is the first attempt)" : string.Join("\n", evtFeedback)),
            ["ALLOWED_ROOTS"] = string.Join(" or ", PatchPolicy.AllowedRoots.Select(r => r + "**")),
            ["MAX_LINES"] = PatchPolicy.MaxChangedLines.ToString(System.Globalization.CultureInfo.InvariantCulture),
        });

        var agtResult = await CompleteAsync(ctx, llmPrompt, evtItems, ct);
        if (!agtResult.Succeeded) return agtResult;

        var remProposal = RemediationProposal.TryParse(agtResult.Summary);
        var remVerdict = PatchPolicy.Evaluate(remProposal?.Diff);
        if (remProposal is null || !remVerdict.IsAllowed)
        {
            var remWhy = string.Join("; ", remVerdict.Reasons);
            LogPolicyViolation(_agtLogger, remWhy);
            return Fail($"Generated diff violates the patch policy: {remWhy}", evtItems);
        }

        return agtResult;
    }

    protected override AgentResult BuildResult(JsonElement llmJson, AgentContext ctx)
    {
        var agtNext = ReadStrings(llmJson, "next_actions");
        var remSummary = ReadString(llmJson, "summary") ?? string.Empty;
        if (!ReadBool(llmJson, "succeeded"))
            return new AgentResult(Name, false, remSummary.Length > 0 ? remSummary : "No fix proposed", [], [], agtNext);

        var remDiff = ReadString(llmJson, "diff");
        if (string.IsNullOrWhiteSpace(remDiff))
            return new AgentResult(Name, false, "Response contained no diff", [], [], agtNext);

        var remProposal = new RemediationProposal(
            Summary: remSummary,
            Diff: remDiff.EndsWith('\n') ? remDiff : remDiff + "\n",
            Explanation: ReadString(llmJson, "explanation") ?? remSummary,
            Risks: ReadString(llmJson, "risks") ?? string.Empty);

        return new AgentResult(Name, true, remProposal.ToJson(), [], [], agtNext);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "RemediationAgent: generated diff rejected by the patch policy: {Reasons}")]
    private static partial void LogPolicyViolation(ILogger logger, string reasons);
}
