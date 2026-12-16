using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Sentinel.AgentTests.Fakes;
using Sentinel.Agents.CodeAnalysis;
using Sentinel.Agents.Diagnosis;
using Sentinel.Agents.Investigation;
using Sentinel.Agents.Llm;
using Sentinel.Agents.Remediation;
using Sentinel.Agents.Verification;
using Sentinel.Application.Orchestration;
using Sentinel.Contracts;
using Sentinel.Domain;
using Sentinel.Domain.Entities;

namespace Sentinel.AgentTests.Orchestration;

[Trait("Category", "Agent")]
public sealed class ReplayEndToEndTests
{
    internal static OrchestrationHarness WithRealAgents(ILlmProvider? llmInner = null, string rpoSource = "class PaymentProcessor {}")
    {
        var h = new OrchestrationHarness();
        var llm = new MeteredLlmProvider(llmInner ?? new ReplayLlmProvider(), h.Meter, Microsoft.Extensions.Options.Options.Create(new OrchestrationOptions()));
        var telemetry = Substitute.For<ITelemetryQuery>();
        telemetry.GetMetricSeriesAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<DateTimeOffset>(), Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>())
            .Returns(c => Task.FromResult<IReadOnlyList<MetricPoint>>([new MetricPoint((DateTimeOffset)c[3], 0.47, new Dictionary<string, string>())]));
        telemetry.SearchLogsAsync(Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<DateTimeOffset>(), Arg.Any<DateTimeOffset>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<LogRecord>>([]));
        telemetry.GetSlowTracesAsync(Arg.Any<string>(), Arg.Any<DateTimeOffset>(), Arg.Any<DateTimeOffset>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<TraceSummary>>([]));
        var repo = Substitute.For<IRepositoryReader>();
        repo.GetRecentCommitsAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<CommitInfo>>([new CommitInfo("9c41e2d0000", "perf", "dev", h.Clock.UtcNow, ["demo/PaymentsApi/src/Services/PaymentProcessor.cs"])]));
        repo.GetCommitDiffAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns("diff");
        repo.GetFileAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<RepoFile?>(new RepoFile("demo/PaymentsApi/src/Services/PaymentProcessor.cs", rpoSource, "sha")));

        h.Build(
        [
            new InvestigationAgent(llm, h.Clock, telemetry, NullLogger<InvestigationAgent>.Instance),
            new DiagnosisAgent(llm, h.Clock, NullLogger<DiagnosisAgent>.Instance),
            new CodeAnalysisAgent(llm, h.Clock, repo, NullLogger<CodeAnalysisAgent>.Instance),
            new RemediationAgent(llm, h.Clock, repo, NullLogger<RemediationAgent>.Instance),
            new VerificationAgent(llm, h.Clock, telemetry, NullLogger<VerificationAgent>.Instance),
        ]);
        return h;
    }

    [Fact]
    [Trait("Id", "AI-E01")]
    public async Task RealAgents_WithReplay_ReachAwaitingApproval_WithTheRecordedPatch()
    {
        var h = WithRealAgents();
        var id = await h.NewIncidentAsync();
        await h.RunUntilAsync(id, IncidentState.AwaitingApproval);

        var inc = h.Get(id);
        inc.Remediations.ShouldHaveSingleItem().Diff.ShouldBe(ReplayLlmProvider.ReplayPatch);
        inc.Findings.ShouldContain(f => f.Kind == FindingKind.CodeLocation && f.Description.StartsWith("demo/PaymentsApi/src/Services/PaymentProcessor.cs:ProcessPaymentAsync"));
        inc.Findings.ShouldContain(f => f.Kind == FindingKind.Hypothesis);
        inc.Evidence.ShouldContain(e => e.Type == EvidenceType.Metric);
        inc.Evidence.ShouldContain(e => e.Type == EvidenceType.Commit);
    }

    [Fact]
    [Trait("Id", "AI-E01b")]
    public async Task RealAgents_RecordModelAndTokens_OnEveryRun()
    {
        var h = WithRealAgents();
        var id = await h.NewIncidentAsync();
        await h.RunUntilAsync(id, IncidentState.AwaitingApproval);

        var runs = h.Get(id).Investigations.SelectMany(i => i.AgentRuns).ToList();
        runs.Count.ShouldBe(4);
        runs.ShouldAllBe(r => r.Model == "gemini-2.0-flash-replay" && r.InputTokens > 0 && r.OutputTokens > 0);
        h.Events.OfType(IncidentEventTypes.AgentCompleted)
            .Select(e => System.Text.Json.JsonDocument.Parse(e.Payload).RootElement.GetProperty("tokens").GetInt32())
            .ShouldAllBe(t => t > 0);
    }

    [Fact]
    [Trait("Id", "AI-E02")]
    public async Task RealAgents_WithReplay_WorkForMultipleIncidents()
    {
        var h = WithRealAgents();
        var first = await h.NewIncidentAsync();
        var second = await h.NewIncidentAsync();
        await h.RunUntilAsync(first, IncidentState.AwaitingApproval);
        await h.RunUntilAsync(second, IncidentState.AwaitingApproval);
    }

    [Fact]
    [Trait("Id", "AI-E03")]
    public async Task RealAgents_WithReplay_ResolveEndToEnd()
    {
        var h = WithRealAgents();
        var id = await h.ResolvedAsync();
        h.State(id).ShouldBe(IncidentState.Resolved);
    }
}
