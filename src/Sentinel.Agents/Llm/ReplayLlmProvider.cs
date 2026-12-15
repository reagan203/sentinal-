using System.Collections.Frozen;
using System.Text.Json;
using Sentinel.Application.Orchestration;
using Sentinel.Contracts;

namespace Sentinel.Agents.Llm;

public sealed class ReplayLlmProvider : ILlmProvider
{
    public const string ReplayPatch =
        "--- a/demo/PaymentsApi/src/Services/PaymentProcessor.cs\n" +
        "+++ b/demo/PaymentsApi/src/Services/PaymentProcessor.cs\n" +
        "@@ -40,5 +40,5 @@ public class PaymentProcessor\n" +
        "     public async Task<PaymentResult> ProcessAsync(PaymentRequest request, CancellationToken ct)\n" +
        "     {\n" +
        "-        var conn = new NpgsqlConnection(_connectionString);\n" +
        "+        await using var conn = new NpgsqlConnection(_connectionString);\n" +
        "         await conn.OpenAsync(ct);\n" +
        "         await using var cmd = conn.CreateCommand();\n";

    private readonly FrozenDictionary<string, LlmResponse> _agtResponses;
    private readonly string _llmModel;

    public ReplayLlmProvider(string llmModel = "gemini-2.0-flash-replay")
    {
        _llmModel = llmModel;
        _agtResponses = BuildRecordings().ToFrozenDictionary(StringComparer.Ordinal);
    }

    public IReadOnlyCollection<string> RecordedAgents => _agtResponses.Keys;

    public Task<LlmResponse> CompleteAsync(LlmRequest llmReq, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(_agtResponses.TryGetValue(llmReq.Agent, out var llmResp) ? llmResp : Unrecorded(llmReq.Agent));
    }

    private Dictionary<string, LlmResponse> BuildRecordings() => new()
    {
        [AgentNames.Investigation] = Recording(420, 180, new
        {
            succeeded = true,
            summary = "DB connection pool exhaustion on payments-api is causing cascading 5xx errors.",
            evidence_summary = new[]
            {
                "error_rate: 0.47 (threshold 0.10)",
                "pool_usage_pct: 98%",
                "p95_latency_ms >= 8200 ms (saturated)",
                "log: 'The connection pool has been exhausted, either raise Max Pool Size (currently 100) or Timeout (currently 15 seconds)'",
            },
            next_actions = new[] { "diagnose" },
        }),
        [AgentNames.Diagnosis] = Recording(560, 220, new
        {
            succeeded = true,
            summary = "Most likely an NpgsqlConnection that is never disposed in PaymentProcessor.ProcessAsync, exhausting the pool under load.",
            hypotheses = new object[]
            {
                new { description = "Connection leak in PaymentProcessor.ProcessAsync", confidence = 0.92, disproof = "Pool usage stays high after a restart with no code change" },
                new { description = "Max pool size too low for the traffic volume", confidence = 0.35, disproof = "Pool exhausts even with no connection leaks" },
            },
            next_actions = new[] { "analyze_code" },
        }),
        [AgentNames.CodeAnalysis] = Recording(780, 260, new
        {
            succeeded = true,
            summary = "Commit 9c41e2d dropped 'await using' on the NpgsqlConnection in PaymentProcessor.ProcessAsync.",
            file = "demo/PaymentsApi/src/Services/PaymentProcessor.cs",
            method = "ProcessAsync",
            line_start = 40,
            line_end = 44,
            introducing_commit = "9c41e2d",
            root_cause_description = "The connection opened in ProcessAsync is never disposed, so every request leaks one pooled connection until the pool is exhausted.",
            confidence = 0.9,
            next_actions = new[] { "remediate" },
        }),
        [AgentNames.Remediation] = Recording(640, 340, new
        {
            succeeded = true,
            summary = "Dispose the NpgsqlConnection in PaymentProcessor.ProcessAsync with 'await using'.",
            diff = ReplayPatch,
            explanation = "The NpgsqlConnection was opened but never disposed, exhausting the pool. 'await using' returns it to the pool on every code path.",
            risks = "Minimal: only the connection lifetime changes. Existing tests cover the happy path.",
            next_actions = new[] { "validate" },
        }),
        [AgentNames.Verification] = Recording(310, 140, new
        {
            succeeded = true,
            summary = "Recovery confirmed: error_rate 0.003 (was 0.47), pool_usage_pct 12 (was 98), p95_latency_ms 180 (was >= 8200).",
            verdict = "Passed",
            next_actions = new[] { "resolve" },
        }),
    };

    private LlmResponse Recording(int tknIn, int tknOut, object llmContent) =>
        new(_llmModel, JsonSerializer.Serialize(llmContent), tknIn, tknOut);

    private LlmResponse Unrecorded(string agtName) => new(
        _llmModel,
        JsonSerializer.Serialize(new { succeeded = false, summary = $"[replay] No recorded response for agent '{agtName}'", next_actions = Array.Empty<string>() }),
        0,
        0);
}
