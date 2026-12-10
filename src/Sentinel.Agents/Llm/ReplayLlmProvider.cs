using System.Collections.Concurrent;
using System.Text.Json;
using Sentinel.Contracts;

namespace Sentinel.Agents.Llm;

/// <summary>
/// Deterministic replay LLM provider for fixture mode and offline demos (AI-01, deep-end A1/A5).
/// Responses are recorded per (agent, prompt-hash) and replayed in order on each key.
/// </summary>
public sealed class ReplayLlmProvider : ILlmProvider
{
    private readonly ConcurrentDictionary<string, Queue<LlmResponse>> _responses = new();
    private readonly string _defaultModel;

    public ReplayLlmProvider(string defaultModel = "gemini-2.0-flash-replay")
    {
        _defaultModel = defaultModel;
        LoadBuiltInResponses();
    }

    public Task<LlmResponse> CompleteAsync(LlmRequest request, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var key = request.Agent;
        if (_responses.TryGetValue(key, out var queue) && queue.Count > 0)
        {
            return Task.FromResult(queue.Dequeue());
        }

        // Fallback: return a minimal valid response so the demo does not crash.
        return Task.FromResult(BuildFallback(request));
    }

    /// <summary>Loads the canned responses for the INC-1042 demo scenario.</summary>
    private void LoadBuiltInResponses()
    {
        Enqueue("InvestigationAgent", new LlmResponse(
            Model: _defaultModel,
            Content: JsonSerializer.Serialize(new
            {
                succeeded = true,
                summary = "DB connection pool exhaustion on payments-api causing cascading 5xx errors.",
                evidence_summary = new[]
                {
                    "error_rate: 0.47 (threshold 0.10)",
                    "pool_usage_pct: 98%",
                    "p95_latency_ms: 8200ms (saturated)",
                    "log: 'The connection pool has been exhausted, either raise Max Pool Size (currently 100) or Timeout (currently 15 seconds)'",
                },
                next_actions = new[] { "diagnose" },
            }),
            InputTokens: 420,
            OutputTokens: 180));

        Enqueue("DiagnosisAgent", new LlmResponse(
            Model: _defaultModel,
            Content: JsonSerializer.Serialize(new
            {
                succeeded = true,
                summary = "Root cause: NpgsqlConnection not disposed in PaymentProcessor.ProcessAsync, causing pool exhaustion under load.",
                hypotheses = new[]
                {
                    new { kind = "Hypothesis", description = "Connection leak in PaymentProcessor.ProcessAsync", confidence = 0.92, disproof = "If pool usage drops after restart without code change" },
                    new { kind = "Hypothesis", description = "Max pool size too low for traffic volume", confidence = 0.35, disproof = "If pool exhausts even with no connection leaks" },
                },
                next_actions = new[] { "analyze_code" },
            }),
            InputTokens: 560,
            OutputTokens: 220));

        Enqueue("CodeAnalysisAgent", new LlmResponse(
            Model: _defaultModel,
            Content: JsonSerializer.Serialize(new
            {
                succeeded = true,
                summary = "Commit 9c41e2d introduced a missing 'await using' on NpgsqlConnection in PaymentProcessor.ProcessAsync at line 42.",
                file = "demo/PaymentsApi/src/Services/PaymentProcessor.cs",
                method = "ProcessAsync",
                line_start = 38,
                line_end = 55,
                introducing_commit = "9c41e2d",
                next_actions = new[] { "remediate" },
            }),
            InputTokens: 780,
            OutputTokens: 260));

        Enqueue("RemediationAgent", new LlmResponse(
            Model: _defaultModel,
            Content: JsonSerializer.Serialize(new
            {
                succeeded = true,
                summary = "Add 'await using' to NpgsqlConnection in PaymentProcessor.ProcessAsync to ensure disposal on all code paths.",
                diff = @"--- a/demo/PaymentsApi/src/Services/PaymentProcessor.cs
+++ b/demo/PaymentsApi/src/Services/PaymentProcessor.cs
@@ -39,7 +39,7 @@ public class PaymentProcessor
         public async Task<PaymentResult> ProcessAsync(PaymentRequest request, CancellationToken ct)
         {
-            var conn = new NpgsqlConnection(_connectionString);
-            await conn.OpenAsync(ct);
+            await using var conn = new NpgsqlConnection(_connectionString);
+            await conn.OpenAsync(ct);
             await using var cmd = conn.CreateCommand();",
                risks = "Minimal: change only affects connection lifecycle. Existing tests cover the happy path.",
                explanation = "The NpgsqlConnection was opened but never disposed, causing pool exhaustion. 'await using' ensures disposal via IAsyncDisposable.",
                next_actions = new[] { "validate" },
            }),
            InputTokens: 640,
            OutputTokens: 340));

        Enqueue("VerificationAgent", new LlmResponse(
            Model: _defaultModel,
            Content: JsonSerializer.Serialize(new
            {
                succeeded = true,
                summary = "Recovery confirmed: error_rate 0.003 (was 0.47), pool_usage_pct 12% (was 98%), p95_latency_ms 180ms (was 8200ms).",
                verdict = "Passed",
                next_actions = new[] { "resolve" },
            }),
            InputTokens: 310,
            OutputTokens: 140));
    }

    private void Enqueue(string agent, LlmResponse response)
    {
        _responses.GetOrAdd(agent, _ => new Queue<LlmResponse>()).Enqueue(response);
    }

    private LlmResponse BuildFallback(LlmRequest request) => new(
        Model: _defaultModel,
        Content: JsonSerializer.Serialize(new
        {
            succeeded = true,
            summary = $"[replay fallback] No recorded response for agent '{request.Agent}'.",
            next_actions = Array.Empty<string>(),
        }),
        InputTokens: 0,
        OutputTokens: 0);
}
