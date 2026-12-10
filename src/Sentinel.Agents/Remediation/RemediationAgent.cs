using System.Text.Json;
using Microsoft.Extensions.Logging;
using Sentinel.Contracts;
using Sentinel.Domain;
using Sentinel.Domain.Entities;

namespace Sentinel.Agents.Remediation;

/// <summary>
/// Generates a unified diff patch for the identified code location.
/// The diff must stay within the 200-line cap and the allowed path allowlist.
/// </summary>
public sealed class RemediationAgent : AgentBase
{
    private readonly IRepositoryReader _repo;

    public RemediationAgent(ILlmProvider llm, IClock clock, IRepositoryReader repo,
        ILogger<RemediationAgent> logger) : base(llm, clock, logger)
    {
        _repo = repo;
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
        var evidence = new List<EvidenceItem>();

        // Find the code location finding
        var codeLocation = ctx.PreviousFindings.FirstOrDefault(f => f.Kind == FindingKind.CodeLocation);
        var fileContent = string.Empty;
        var filePath = string.Empty;

        if (codeLocation is not null)
        {
            // Extract file path from "file:method lines X-Y" format
            var parts = codeLocation.Description.Split(':');
            if (parts.Length >= 1)
            {
                filePath = parts[0].Trim();
                var file = await _repo.GetFileAsync(ctx.RepositoryId, filePath, null, ct);
                if (file is not null)
                {
                    fileContent = file.Content;
                    evidence.Add(MakeEvidence(ctx, EvidenceType.CodeRef, "github", $"file:{filePath}",
                        new { path = filePath, blobSha = file.BlobSha, lineCount = fileContent.Split('\n').Length }));
                }
            }
        }

        var prompt = BuildPrompt(ctx with { Evidence = [.. ctx.Evidence, .. evidence] })
            .Replace("{{FILE_CONTENT}}", Truncate(fileContent, 3000));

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

        // Validate the diff against our path allowlist (AI-side complement to DiffPolicy)
        if (llmResult.Succeeded)
        {
            var diff = ExtractDiff(response.Content);
            if (!IsAllowedDiff(diff))
            {
                Logger.LogWarning("RemediationAgent generated a diff that violates path policy");
                return new AgentResult(Name, false, "Generated diff violates path allowlist policy", evidence, [], []);
            }
        }

        return new AgentResult(Name, llmResult.Succeeded, llmResult.Summary, evidence, llmResult.Findings, llmResult.NextActions);
    }

    protected override string BuildPrompt(AgentContext ctx)
    {
        var base1 = base.BuildPrompt(ctx);
        return base1.Replace("{{FILE_CONTENT}}", "(injected)");
    }

    protected override AgentResult BuildResult(JsonElement json, LlmResponse response, AgentContext ctx)
    {
        var succeeded = json.TryGetProperty("succeeded", out var s) && s.GetBoolean();
        var summary = json.TryGetProperty("summary", out var sum) ? sum.GetString() ?? string.Empty : string.Empty;
        var nextActions = json.TryGetProperty("next_actions", out var na)
            ? na.EnumerateArray().Select(x => x.GetString() ?? string.Empty).ToList()
            : new List<string>();

        // The diff is extracted by the orchestrator from the raw LLM content
        return new AgentResult(Name, succeeded, response.Content, [], [], nextActions);
    }

    private static string ExtractDiff(string content)
    {
        try
        {
            var json = JsonDocument.Parse(content.Trim().TrimStart('`').TrimEnd('`'));
            if (json.RootElement.TryGetProperty("diff", out var d))
                return d.GetString() ?? string.Empty;
        }
        catch { }
        return content;
    }

    private static bool IsAllowedDiff(string diff)
    {
        if (string.IsNullOrWhiteSpace(diff)) return false;

        var lines = diff.Split('\n');
        var totalChangedLines = lines.Count(l => l.StartsWith('+') || l.StartsWith('-'));
        if (totalChangedLines > 200)
        {
            return false;
        }

        foreach (var line in lines.Where(l => l.StartsWith("--- ") || l.StartsWith("+++ ")))
        {
            var path = line[4..].Trim();
            if (path == "/dev/null") continue;
            // Strip a/ or b/ git diff prefix
            if (path.StartsWith("a/") || path.StartsWith("b/")) path = path[2..];

            if (!path.StartsWith("demo/PaymentsApi/src/") && !path.StartsWith("demo/PaymentsApi/tests/"))
                return false;

            if (path.Contains("..")) return false;

            var lower = path.ToLowerInvariant();
            if (lower.EndsWith(".csproj") || lower.EndsWith(".props") || lower.EndsWith(".targets") ||
                lower.EndsWith("packages.lock.json") || lower.EndsWith("nuget.config") || lower.EndsWith("global.json"))
                return false;
        }

        return true;
    }
}
