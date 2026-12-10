using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Sentinel.Contracts;
using Sentinel.Domain;
using Sentinel.Domain.Entities;

namespace Sentinel.Agents;

public abstract class AgentBase : IIncidentAgent
{
    protected readonly ILlmProvider _agtLlm;
    protected readonly IClock _tsClock;
    protected readonly ILogger _agtLogger;

    protected AgentBase(ILlmProvider agtLlm, IClock tsClock, ILogger agtLogger)
    {
        _agtLlm = agtLlm;
        _tsClock = tsClock;
        _agtLogger = agtLogger;
    }

    public abstract string Name { get; }

    protected abstract string PromptTemplate { get; }

    public virtual async Task<AgentResult> ExecuteAsync(AgentContext ctx, CancellationToken ct)
    {
        var llmPrompt = BuildPrompt(ctx);
        var llmReq = new LlmRequest(Name, llmPrompt);

        LlmResponse llmResp;
        try
        {
            llmResp = await _agtLlm.CompleteAsync(llmReq, ct);
        }
        catch (Exception ex)
        {
            _agtLogger.LogWarning(ex, "Agent {Name} LLM call failed", Name);
            return Fail($"LLM call failed: {ex.Message}");
        }

        return ParseResponse(llmResp, ctx);
    }

    protected virtual string BuildPrompt(AgentContext ctx)
    {
        var evtSummary = ctx.Evidence.Count == 0
            ? "(none yet)"
            : string.Join("\n", ctx.Evidence.Take(20).Select(e => $"- [{e.Type}] {e.Source}: {Truncate(e.Content, 200)}"));

        var fndSummary = ctx.PreviousFindings.Count == 0
            ? "(none yet)"
            : string.Join("\n", ctx.PreviousFindings.Select(f => $"- [{f.Kind}] {f.Description} (confidence: {f.Confidence:P0})"));

        return PromptTemplate
            .Replace("{{SERVICE}}", ctx.ServiceName)
            .Replace("{{INCIDENT_ID}}", ctx.IncidentId.ToString())
            .Replace("{{ATTEMPT}}", ctx.Attempt.ToString())
            .Replace("{{EVIDENCE}}", evtSummary)
            .Replace("{{FINDINGS}}", fndSummary);
    }

    protected virtual AgentResult ParseResponse(LlmResponse llmResp, AgentContext ctx)
    {
        try
        {
            var llmContent = llmResp.Content.Trim();
            if (llmContent.StartsWith("```json")) llmContent = llmContent[7..];
            if (llmContent.StartsWith("```")) llmContent = llmContent[3..];
            if (llmContent.EndsWith("```")) llmContent = llmContent[..^3];

            var llmJson = JsonDocument.Parse(llmContent.Trim());
            return BuildResult(llmJson.RootElement, llmResp, ctx);
        }
        catch (JsonException ex)
        {
            _agtLogger.LogWarning(ex, "Agent {Name} failed to parse LLM JSON response", Name);
            return new AgentResult(Name, true, llmResp.Content, [], [], []);
        }
    }

    protected virtual AgentResult BuildResult(JsonElement llmJson, LlmResponse llmResp, AgentContext ctx)
    {
        var agtSucceeded = llmJson.TryGetProperty("succeeded", out var s) && s.GetBoolean();
        var agtSummary = llmJson.TryGetProperty("summary", out var sum) ? sum.GetString() ?? Name : Name;
        var agtNextActions = llmJson.TryGetProperty("next_actions", out var na)
            ? na.EnumerateArray().Select(x => x.GetString() ?? string.Empty).ToList()
            : new List<string>();

        return new AgentResult(Name, agtSucceeded, agtSummary, [], [], agtNextActions);
    }

    protected static AgentResult Fail(string agtReason) =>
        new(string.Empty, false, agtReason, [], [], []);

    protected EvidenceItem MakeEvidence(AgentContext ctx, EvidenceType evtType, string evtSource, string evtToolCallId, object evtContent) =>
        new(Guid.NewGuid(), ctx.IncidentId, evtType, evtSource, evtToolCallId, JsonSerializer.Serialize(evtContent), _tsClock.UtcNow);

    protected static string Truncate(string s, int max) =>
        s.Length <= max ? s : s[..max] + "…";

    protected static string PromptHash(string llmPrompt)
    {
        var tknHash = SHA256.HashData(Encoding.UTF8.GetBytes(llmPrompt));
        return Convert.ToHexString(tknHash)[..16].ToLowerInvariant();
    }
}
