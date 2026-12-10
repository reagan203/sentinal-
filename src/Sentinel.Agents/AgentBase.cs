using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Sentinel.Contracts;
using Sentinel.Domain;
using Sentinel.Domain.Entities;

namespace Sentinel.Agents;

/// <summary>Base class for all incident agents. Loads the versioned prompt, calls the LLM once, parses JSON.</summary>
public abstract class AgentBase : IIncidentAgent
{
    protected readonly ILlmProvider Llm;
    protected readonly IClock Clock;
    protected readonly ILogger Logger;

    protected AgentBase(ILlmProvider llm, IClock clock, ILogger logger)
    {
        Llm = llm;
        Clock = clock;
        Logger = logger;
    }

    public abstract string Name { get; }

    protected abstract string PromptTemplate { get; }

    public virtual async Task<AgentResult> ExecuteAsync(AgentContext ctx, CancellationToken ct)
    {
        var prompt = BuildPrompt(ctx);
        var request = new LlmRequest(Name, prompt);

        LlmResponse response;
        try
        {
            response = await Llm.CompleteAsync(request, ct);
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Agent {Name} LLM call failed", Name);
            return Fail($"LLM call failed: {ex.Message}");
        }

        return ParseResponse(response, ctx);
    }

    protected virtual string BuildPrompt(AgentContext ctx)
    {
        var evidenceSummary = ctx.Evidence.Count == 0
            ? "(none yet)"
            : string.Join("\n", ctx.Evidence.Take(20).Select(e => $"- [{e.Type}] {e.Source}: {Truncate(e.Content, 200)}"));

        var findingsSummary = ctx.PreviousFindings.Count == 0
            ? "(none yet)"
            : string.Join("\n", ctx.PreviousFindings.Select(f => $"- [{f.Kind}] {f.Description} (confidence: {f.Confidence:P0})"));

        return PromptTemplate
            .Replace("{{SERVICE}}", ctx.ServiceName)
            .Replace("{{INCIDENT_ID}}", ctx.IncidentId.ToString())
            .Replace("{{ATTEMPT}}", ctx.Attempt.ToString())
            .Replace("{{EVIDENCE}}", evidenceSummary)
            .Replace("{{FINDINGS}}", findingsSummary);
    }

    protected virtual AgentResult ParseResponse(LlmResponse response, AgentContext ctx)
    {
        try
        {
            var content = response.Content.Trim();
            // Strip markdown code fences if present
            if (content.StartsWith("```json")) content = content[7..];
            if (content.StartsWith("```")) content = content[3..];
            if (content.EndsWith("```")) content = content[..^3];

            var json = JsonDocument.Parse(content.Trim());
            return BuildResult(json.RootElement, response, ctx);
        }
        catch (JsonException ex)
        {
            Logger.LogWarning(ex, "Agent {Name} failed to parse LLM JSON response", Name);
            // Return a best-effort result from plain text
            return new AgentResult(Name, true, response.Content, [], [], []);
        }
    }

    protected virtual AgentResult BuildResult(JsonElement json, LlmResponse response, AgentContext ctx)
    {
        var succeeded = json.TryGetProperty("succeeded", out var s) && s.GetBoolean();
        var summary = json.TryGetProperty("summary", out var sum) ? sum.GetString() ?? Name : Name;
        var nextActions = json.TryGetProperty("next_actions", out var na)
            ? na.EnumerateArray().Select(x => x.GetString() ?? string.Empty).ToList()
            : new List<string>();

        return new AgentResult(Name, succeeded, summary, [], [], nextActions);
    }

    protected static AgentResult Fail(string reason) =>
        new(string.Empty, false, reason, [], [], []);

    protected EvidenceItem MakeEvidence(AgentContext ctx, EvidenceType type, string source, string toolCallId, object content) =>
        new(Guid.NewGuid(), ctx.IncidentId, type, source, toolCallId, JsonSerializer.Serialize(content), Clock.UtcNow);

    protected static string Truncate(string s, int max) =>
        s.Length <= max ? s : s[..max] + "…";

    protected static string PromptHash(string prompt)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(prompt));
        return Convert.ToHexString(hash)[..16].ToLowerInvariant();
    }
}
