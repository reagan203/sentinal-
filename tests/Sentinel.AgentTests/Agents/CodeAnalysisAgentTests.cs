using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Sentinel.AgentTests.Fakes;
using Sentinel.Agents.CodeAnalysis;
using Sentinel.Contracts;
using Sentinel.Domain;

namespace Sentinel.AgentTests.Agents;

[Trait("Category", "Agent")]
public sealed class CodeAnalysisAgentTests
{
    private static string SuccessJson(string file = "demo/PaymentsApi/src/Services/PaymentProcessor.cs") =>
        JsonSerializer.Serialize(new
        {
            succeeded = true,
            summary = "Root cause in ProcessAsync at line 42",
            file,
            method = "ProcessAsync",
            line_start = 38,
            line_end = 55,
            introducing_commit = "9c41e2d",
            root_cause_description = "Missing await using on NpgsqlConnection",
            confidence = 0.95,
            next_actions = new[] { "remediate" },
        });

    private static CodeAnalysisAgent Make(string responseJson, IRepositoryReader? repo = null)
    {
        var llm = Substitute.For<ILlmProvider>();
        llm.CompleteAsync(Arg.Any<LlmRequest>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new LlmResponse("m", responseJson, 10, 20)));
        repo ??= Substitute.For<IRepositoryReader>();
        var commits = new List<CommitInfo>
        {
            new("9c41e2d1234", "fix: improve perf", "dev", DateTimeOffset.UtcNow.AddHours(-2),
                new[] { "demo/PaymentsApi/src/Services/PaymentProcessor.cs" }),
        };
        repo.GetRecentCommitsAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<CommitInfo>>(commits));
        repo.GetCommitDiffAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult("--- a/demo/PaymentsApi/src/Services/PaymentProcessor.cs\n+++ b/..."));
        return new CodeAnalysisAgent(llm, new ManualClock(), repo, NullLogger<CodeAnalysisAgent>.Instance);
    }

    [Fact]
    [Trait("Id", "AI-T30")]
    public async Task ExecuteAsync_Success_ProducesRootCauseAndCodeLocationFindings()
    {
        var agent = Make(SuccessJson());
        var result = await agent.ExecuteAsync(IncidentFactory.MakeCtx(), CancellationToken.None);
        result.Succeeded.ShouldBeTrue();
        result.Findings.ShouldContain(f => f.Kind == FindingKind.RootCause);
        result.Findings.ShouldContain(f => f.Kind == FindingKind.CodeLocation);
    }

    [Fact]
    [Trait("Id", "AI-T31")]
    public async Task ExecuteAsync_CommitDataInjectedIntoPrompt()
    {
        string? capturedPrompt = null;
        var llm = Substitute.For<ILlmProvider>();
        llm.CompleteAsync(Arg.Any<LlmRequest>(), Arg.Any<CancellationToken>())
            .Returns(c =>
            {
                capturedPrompt = ((LlmRequest)c[0]).Prompt;
                return Task.FromResult(new LlmResponse("m", SuccessJson(), 1, 1));
            });
        var repo = Substitute.For<IRepositoryReader>();
        repo.GetRecentCommitsAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<CommitInfo>>(new List<CommitInfo>
            {
                new("abc12345", "fix payment leak", "dev", DateTimeOffset.UtcNow, new[] { "demo/PaymentsApi/src/X.cs" }),
            }));
        repo.GetCommitDiffAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult("diff content here"));
        var agent = new CodeAnalysisAgent(llm, new ManualClock(), repo, NullLogger<CodeAnalysisAgent>.Instance);
        await agent.ExecuteAsync(IncidentFactory.MakeCtx(), CancellationToken.None);

        capturedPrompt.ShouldNotBeNull();
        capturedPrompt.ShouldNotContain("{{COMMITS}}");
        capturedPrompt.ShouldNotContain("{{DIFF}}");
        capturedPrompt.ShouldContain("abc12345");
        capturedPrompt.ShouldContain("diff content here");
    }

    [Fact]
    [Trait("Id", "AI-T32")]
    public async Task ExecuteAsync_CommitsCollectedAsEvidence()
    {
        var agent = Make(SuccessJson());
        var result = await agent.ExecuteAsync(IncidentFactory.MakeCtx(), CancellationToken.None);
        result.NewEvidence.ShouldContain(e => e.Source == "github" && e.ToolCallId.StartsWith("commits:"));
    }

    [Fact]
    [Trait("Id", "AI-T33")]
    public async Task ExecuteAsync_NoRelevantCommit_DiffIsNotFound()
    {
        var llm = Substitute.For<ILlmProvider>();
        llm.CompleteAsync(Arg.Any<LlmRequest>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new LlmResponse("m", SuccessJson(), 1, 1)));
        var repo = Substitute.For<IRepositoryReader>();
        repo.GetRecentCommitsAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<CommitInfo>>(new List<CommitInfo>
            {
                new("abc12345", "docs update", "dev", DateTimeOffset.UtcNow, new[] { "README.md" }),
            }));
        var agent = new CodeAnalysisAgent(llm, new ManualClock(), repo, NullLogger<CodeAnalysisAgent>.Instance);
        var result = await agent.ExecuteAsync(IncidentFactory.MakeCtx(), CancellationToken.None);
        result.NewEvidence.ShouldNotContain(e => e.ToolCallId.StartsWith("diff:"));
    }

    [Fact]
    [Trait("Id", "AI-T34")]
    public async Task ExecuteAsync_LlmFails_ReturnsFailedWithEvidencePreserved()
    {
        var llm = Substitute.For<ILlmProvider>();
        llm.CompleteAsync(Arg.Any<LlmRequest>(), Arg.Any<CancellationToken>())
            .Returns<Task<LlmResponse>>(_ => throw new Exception("LLM down"));
        var repo = Substitute.For<IRepositoryReader>();
        repo.GetRecentCommitsAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<CommitInfo>>(new List<CommitInfo>
            {
                new("abc", "msg", "dev", DateTimeOffset.UtcNow, new[] { "demo/PaymentsApi/src/X.cs" }),
            }));
        repo.GetCommitDiffAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult("diff"));
        var agent = new CodeAnalysisAgent(llm, new ManualClock(), repo, NullLogger<CodeAnalysisAgent>.Instance);
        var result = await agent.ExecuteAsync(IncidentFactory.MakeCtx(), CancellationToken.None);
        result.Succeeded.ShouldBeFalse();
        result.NewEvidence.Count.ShouldBeGreaterThan(0);
    }

    [Fact]
    [Trait("Id", "AI-T35")]
    public async Task ExecuteAsync_AgentNameIsCorrect()
    {
        var agent = Make(SuccessJson());
        var result = await agent.ExecuteAsync(IncidentFactory.MakeCtx(), CancellationToken.None);
        result.AgentName.ShouldBe("CodeAnalysisAgent");
    }

    [Fact]
    [Trait("Id", "AI-T36")]
    public async Task ExecuteAsync_CodeLocationFinding_ContainsFileAndMethod()
    {
        var agent = Make(SuccessJson());
        var result = await agent.ExecuteAsync(IncidentFactory.MakeCtx(), CancellationToken.None);
        var loc = result.Findings.FirstOrDefault(f => f.Kind == FindingKind.CodeLocation);
        loc.ShouldNotBeNull();
        loc.Description.ShouldContain("ProcessAsync");
    }
}
