using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Sentinel.Agents.Llm;
using Sentinel.Contracts;
using Sentinel.Domain;

namespace Sentinel.AgentTests.Orchestration;

[Trait("Category", "LiveLLM")]
public sealed class LiveLlmRehearsalTests
{
    public const string llmVendorEnv = "SENTINEL_LIVE_LLM_PROVIDER";
    public const string llmKeyEnv = "SENTINEL_LIVE_LLM_API_KEY";
    public const string llmModelEnv = "SENTINEL_LIVE_LLM_MODEL";
    public const string llmRunsEnv = "SENTINEL_LIVE_LLM_RUNS";
    private const double llmPassRatio = 0.9;
    private const string rpoCulpritPath = "demo/PaymentsApi/src/Services/PaymentProcessor.cs";

    [Fact]
    [Trait("Id", "AI-T60")]
    public async Task Inc1042_LiveModel_FindsCulpritInNineOfTen()
    {
        var llmKey = Environment.GetEnvironmentVariable(llmKeyEnv);
        if (string.IsNullOrWhiteSpace(llmKey)) Assert.Skip($"Set {llmKeyEnv} (and optionally {llmVendorEnv}, {llmModelEnv}, {llmRunsEnv}) to rehearse against a live model.");

        var llmRuns = int.TryParse(Environment.GetEnvironmentVariable(llmRunsEnv), out var n) && n is > 0 and <= 50 ? n : 10;
        var rpoSource = await File.ReadAllTextAsync(Path.Combine(RepoRoot(), "fixtures", "inc-1042", "repo", "files", rpoCulpritPath), TestContext.Current.CancellationToken);
        using var httpClient = new HttpClient();
        var llmProvider = Provider(httpClient, llmKey);

        var llmOutcomes = new List<string>();
        for (var llmRun = 1; llmRun <= llmRuns; llmRun++)
        {
            var h = ReplayEndToEndTests.WithRealAgents(llmProvider, rpoSource);
            var id = await h.NewIncidentAsync();
            for (var step = 0; step < 30 && h.State(id) is not (IncidentState.AwaitingApproval or IncidentState.Escalated or IncidentState.NeedsHumanInvestigation); step++)
                await h.RunAsync(id);

            var inc = h.Get(id);
            var rpoLocated = inc.Findings.Any(f => f.Kind == FindingKind.CodeLocation && f.Description.StartsWith(rpoCulpritPath, StringComparison.Ordinal));
            var llmTokens = inc.Investigations.SelectMany(i => i.AgentRuns).Sum(r => r.InputTokens + r.OutputTokens);
            llmOutcomes.Add($"{(rpoLocated && inc.State == IncidentState.AwaitingApproval ? "PASS" : "FAIL")} run {llmRun}: {inc.State}, tokens {llmTokens}");
            TestContext.Current.SendDiagnosticMessage(llmOutcomes[^1]);
        }

        var llmPassed = llmOutcomes.Count(o => o.StartsWith("PASS", StringComparison.Ordinal));
        ((double)llmPassed / llmRuns).ShouldBeGreaterThanOrEqualTo(llmPassRatio, string.Join("\n", llmOutcomes));
    }

    private static ILlmProvider Provider(HttpClient httpClient, string llmKey)
    {
        var llmModel = Environment.GetEnvironmentVariable(llmModelEnv);
        return Enum.TryParse<LlmVendor>(Environment.GetEnvironmentVariable(llmVendorEnv), true, out var llmVendor) ? llmVendor switch
        {
            LlmVendor.Anthropic => new AnthropicLlmProvider(httpClient, Options.Create(Configure(new AnthropicOptions(), llmKey, llmModel)), NullLogger<AnthropicLlmProvider>.Instance),
            LlmVendor.OpenAI => new OpenAiLlmProvider(httpClient, Options.Create(Configure(new OpenAiOptions(), llmKey, llmModel)), NullLogger<OpenAiLlmProvider>.Instance),
            _ => Gemini(httpClient, llmKey, llmModel),
        } : Gemini(httpClient, llmKey, llmModel);
    }

    private static GeminiLlmProvider Gemini(HttpClient httpClient, string llmKey, string? llmModel) =>
        new(httpClient, Options.Create(Configure(new GeminiOptions(), llmKey, llmModel)), NullLogger<GeminiLlmProvider>.Instance);

    private static TOpts Configure<TOpts>(TOpts cfgOpts, string llmKey, string? llmModel) where TOpts : LlmHttpOptions
    {
        cfgOpts.cfgApiKey = llmKey;
        if (!string.IsNullOrWhiteSpace(llmModel)) cfgOpts.cfgModel = llmModel;
        return cfgOpts;
    }

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "Sentinel.sln"))) return dir.FullName;
        throw new DirectoryNotFoundException("Sentinel.sln not found above the test output folder");
    }
}
