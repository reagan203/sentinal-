using System.Text.Json;
using Microsoft.Extensions.Logging;
using Sentinel.Contracts;
using Sentinel.Domain;
using Sentinel.Domain.Entities;

namespace Sentinel.Agents.Remediation;

public sealed class RemediationAgent : AgentBase
{
    private readonly IRepositoryReader _rpoReader;

    public RemediationAgent(ILlmProvider agtLlm, IClock tsClock, IRepositoryReader rpoReader,
        ILogger<RemediationAgent> agtLogger) : base(agtLlm, tsClock, agtLogger)
    {
        _rpoReader = rpoReader;
    }

    public override string Name => "RemediationAgent";

    protected override string PromptTemplate => """
        You are the RemediationAgent for Sentinel, an autonomous SRE system.

        SERVICE: {{SERVICE}}
        INCIDENT: {{INCIDENT_ID}}
        ATTEMPT: {{ATTEMPT}}

        ROOT CAUSE AND CODE LOCATION:
        {{FINDINGS}}

        FILE CONTENT:
        {{FILE_CONTENT}}

        PREVIOUS SANDBOX FAILURES (if any):
        {{EVIDENCE}}

        Your task: Generate a minimal unified diff (git diff format) that fixes the root cause.

        STRICT RULES:
        1. Only touch files under demo/PaymentsApi/src/** or demo/PaymentsApi/tests/**
        2. Never touch *.csproj, *.props, *.targets, packages.lock.json, NuGet.Config, global.json
        3. Keep the total diff under 200 lines
        4. Never add symlinks, submodules, or binary patches
        5. Never use '..' in paths

        Respond ONLY with valid JSON:
        {
          "succeeded": true,
          "summary": "<1-2 sentence description of what the fix does>",
          "diff": "<the complete unified diff in git diff format>",
          "explanation": "<detailed explanation of why this fixes the root cause>",
          "risks": "<any risks or caveats>",
          "next_actions": ["validate"]
        }
        """;

    public override async Task<AgentResult> ExecuteAsync(AgentContext ctx, CancellationToken ct)
    {
        var evtItems = new List<EvidenceItem>();

        var fndCodeLocation = ctx.PreviousFindings.FirstOrDefault(f => f.Kind == FindingKind.CodeLocation);
        var rpoFileContent = string.Empty;
        var rpoFilePath = string.Empty;

        if (fndCodeLocation is not null)
        {
            var rpoParts = fndCodeLocation.Description.Split(':');
            if (rpoParts.Length >= 1)
            {
                rpoFilePath = rpoParts[0].Trim();
                var rpoFile = await _rpoReader.GetFileAsync(ctx.RepositoryId, rpoFilePath, null, ct);
                if (rpoFile is not null)
                {
                    rpoFileContent = rpoFile.Content;
                    evtItems.Add(MakeEvidence(ctx, EvidenceType.CodeRef, "github", $"file:{rpoFilePath}",
                        new { path = rpoFilePath, blobSha = rpoFile.BlobSha, lineCount = rpoFileContent.Split('\n').Length }));
                }
            }
        }

        var llmPrompt = BuildPrompt(ctx with { Evidence = [.. ctx.Evidence, .. evtItems] })
            .Replace("{{FILE_CONTENT}}", Truncate(rpoFileContent, 3000));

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

        if (llmResult.Succeeded)
        {
            var rpoDiff = ExtractDiff(llmResp.Content);
            if (!IsAllowedDiff(rpoDiff))
            {
                _agtLogger.LogWarning("RemediationAgent generated a diff that violates path policy");
                return new AgentResult(Name, false, "Generated diff violates path allowlist policy", evtItems, [], []);
            }
        }

        return new AgentResult(Name, llmResult.Succeeded, llmResult.Summary, evtItems, llmResult.Findings, llmResult.NextActions);
    }

    protected override string BuildPrompt(AgentContext ctx)
    {
        var llmBase = base.BuildPrompt(ctx);
        return llmBase.Replace("{{FILE_CONTENT}}", "(injected)");
    }

    protected override AgentResult BuildResult(JsonElement llmJson, LlmResponse llmResp, AgentContext ctx)
    {
        var agtSucceeded = llmJson.TryGetProperty("succeeded", out var s) && s.GetBoolean();
        var agtNextActions = llmJson.TryGetProperty("next_actions", out var na)
            ? na.EnumerateArray().Select(x => x.GetString() ?? string.Empty).ToList()
            : new List<string>();

        return new AgentResult(Name, agtSucceeded, llmResp.Content, [], [], agtNextActions);
    }

    private static string ExtractDiff(string llmContent)
    {
        try
        {
            var llmJson = JsonDocument.Parse(llmContent.Trim().TrimStart('`').TrimEnd('`'));
            if (llmJson.RootElement.TryGetProperty("diff", out var rpoDiff))
                return rpoDiff.GetString() ?? string.Empty;
        }
        catch { }
        return llmContent;
    }

    private static bool IsAllowedDiff(string rpoDiff)
    {
        if (string.IsNullOrWhiteSpace(rpoDiff)) return false;

        var rpoLines = rpoDiff.Split('\n');
        var durChangedLines = rpoLines.Count(l => l.StartsWith('+') || l.StartsWith('-'));
        if (durChangedLines > 200)
            return false;

        foreach (var rpoLine in rpoLines.Where(l => l.StartsWith("--- ") || l.StartsWith("+++ ")))
        {
            var rpoPath = rpoLine[4..].Trim();
            if (rpoPath == "/dev/null") continue;
            if (rpoPath.StartsWith("a/") || rpoPath.StartsWith("b/")) rpoPath = rpoPath[2..];

            if (!rpoPath.StartsWith("demo/PaymentsApi/src/") && !rpoPath.StartsWith("demo/PaymentsApi/tests/"))
                return false;

            if (rpoPath.Contains("..")) return false;

            var rpoPathLower = rpoPath.ToLowerInvariant();
            if (rpoPathLower.EndsWith(".csproj") || rpoPathLower.EndsWith(".props") || rpoPathLower.EndsWith(".targets") ||
                rpoPathLower.EndsWith("packages.lock.json") || rpoPathLower.EndsWith("nuget.config") || rpoPathLower.EndsWith("global.json"))
                return false;
        }

        return true;
    }
}
