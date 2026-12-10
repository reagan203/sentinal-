using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Sentinel.AgentTests.Fakes;
using Sentinel.Agents.Remediation;
using Sentinel.Contracts;
using Sentinel.Domain;
using Sentinel.Domain.Entities;

namespace Sentinel.AgentTests.Agents;

[Trait("Category", "Agent")]
public sealed class RemediationAgentTests
{
    private const string AllowedDiff = @"--- a/demo/PaymentsApi/src/Services/PaymentProcessor.cs
+++ b/demo/PaymentsApi/src/Services/PaymentProcessor.cs
@@ -39,4 +39,4 @@
-            var conn = new NpgsqlConnection(_cs);
+            await using var conn = new NpgsqlConnection(_cs);";

    private static string SuccessJson(string diff = AllowedDiff) => JsonSerializer.Serialize(new
    {
        succeeded = true,
        summary = "Add await using to fix connection leak",
        diff,
        explanation = "NpgsqlConnection was never disposed",
        risks = "Minimal",
        next_actions = new[] { "validate" },
    });

    private static RemediationAgent Make(string responseJson, string fileContent = "code here")
    {
        var llm = Substitute.For<ILlmProvider>();
        llm.CompleteAsync(Arg.Any<LlmRequest>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new LlmResponse("m", responseJson, 10, 20)));
        var repo = Substitute.For<IRepositoryReader>();
        repo.GetFileAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<RepoFile?>(new RepoFile("demo/PaymentsApi/src/Services/PaymentProcessor.cs", fileContent, "abc123")));
        return new RemediationAgent(llm, new ManualClock(), repo, NullLogger<RemediationAgent>.Instance);
    }

    [Fact]
    [Trait("Id", "AI-T40")]
    public async Task ExecuteAsync_AllowedDiff_Succeeds()
    {
        var agent = Make(SuccessJson());
        var ctx = IncidentFactory.MakeCtx();
        var findings = new List<AgentFinding>
        {
            new(FindingKind.CodeLocation, "demo/PaymentsApi/src/Services/PaymentProcessor.cs:ProcessAsync lines 38-55", 0.9m, [], null),
        };
        var result = await agent.ExecuteAsync(ctx with { PreviousFindings = findings }, CancellationToken.None);
        result.Succeeded.ShouldBeTrue();
    }

    [Fact]
    [Trait("Id", "AI-T41")]
    public async Task ExecuteAsync_FileContentInjectedIntoPrompt()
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
        repo.GetFileAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<RepoFile?>(new RepoFile("demo/PaymentsApi/src/Services/PaymentProcessor.cs", "public async Task ProcessAsync() {}", "sha")));
        var agent = new RemediationAgent(llm, new ManualClock(), repo, NullLogger<RemediationAgent>.Instance);
        var findings = new List<AgentFinding>
        {
            new(FindingKind.CodeLocation, "demo/PaymentsApi/src/Services/PaymentProcessor.cs:ProcessAsync lines 1-10", 0.9m, [], null),
        };
        await agent.ExecuteAsync(IncidentFactory.MakeCtx() with { PreviousFindings = findings }, CancellationToken.None);

        var prompt = capturedPrompt ?? throw new InvalidOperationException("prompt not captured");
        prompt.ShouldNotContain("{{FILE_CONTENT}}");
        prompt.ShouldContain("ProcessAsync");
    }

    [Fact]
    [Trait("Id", "AI-T42")]
    public async Task ExecuteAsync_ForbiddenPath_ReturnsFailed()
    {
        var badDiff = @"--- a/src/Sentinel.Worker/Program.cs
+++ b/src/Sentinel.Worker/Program.cs
@@ -1 +1 @@
-//old
+//new";
        var agent = Make(SuccessJson(badDiff));
        var result = await agent.ExecuteAsync(IncidentFactory.MakeCtx(), CancellationToken.None);
        result.Succeeded.ShouldBeFalse();
    }

    [Fact]
    [Trait("Id", "AI-T43")]
    public async Task ExecuteAsync_CsprojModification_ReturnsFailed()
    {
        var badDiff = @"--- a/demo/PaymentsApi/src/PaymentsApi.csproj
+++ b/demo/PaymentsApi/src/PaymentsApi.csproj
@@ -1 +1 @@
-<old/>
+<new/>";
        var agent = Make(SuccessJson(badDiff));
        var result = await agent.ExecuteAsync(IncidentFactory.MakeCtx(), CancellationToken.None);
        result.Succeeded.ShouldBeFalse();
    }

    [Fact]
    [Trait("Id", "AI-T44")]
    public async Task ExecuteAsync_AgentNameIsCorrect()
    {
        var agent = Make(SuccessJson());
        var result = await agent.ExecuteAsync(IncidentFactory.MakeCtx(), CancellationToken.None);
        result.AgentName.ShouldBe("RemediationAgent");
    }

    [Fact]
    [Trait("Id", "AI-T45")]
    public async Task ExecuteAsync_LlmFails_ReturnsFailedWithNoEvidence()
    {
        var llm = Substitute.For<ILlmProvider>();
        llm.CompleteAsync(Arg.Any<LlmRequest>(), Arg.Any<CancellationToken>())
            .Returns<Task<LlmResponse>>(_ => throw new Exception("down"));
        var repo = Substitute.For<IRepositoryReader>();
        repo.GetFileAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<RepoFile?>(null));
        var agent = new RemediationAgent(llm, new ManualClock(), repo, NullLogger<RemediationAgent>.Instance);
        var result = await agent.ExecuteAsync(IncidentFactory.MakeCtx(), CancellationToken.None);
        result.Succeeded.ShouldBeFalse();
    }

    [Fact]
    [Trait("Id", "AI-T46")]
    public async Task IsAllowedDiff_PathTraversal_ReturnsFailed()
    {
        var badDiff = @"--- a/demo/PaymentsApi/src/../../secret.cs
+++ b/demo/PaymentsApi/src/../../secret.cs
@@ -1 +1 @@
-old
+new";
        var agent = Make(SuccessJson(badDiff));
        var result = await agent.ExecuteAsync(IncidentFactory.MakeCtx(), CancellationToken.None);
        result.Succeeded.ShouldBeFalse();
    }

    [Fact]
    [Trait("Id", "AI-T47")]
    public async Task IsAllowedDiff_Over200Lines_ReturnsFailed()
    {
        var lines = new System.Text.StringBuilder();
        lines.AppendLine("--- a/demo/PaymentsApi/src/Services/Big.cs");
        lines.AppendLine("+++ b/demo/PaymentsApi/src/Services/Big.cs");
        lines.AppendLine("@@ -1,201 +1,201 @@");
        for (var i = 0; i < 101; i++)
        {
            lines.AppendLine($"-old{i}");
            lines.AppendLine($"+new{i}");
        }
        var agent = Make(SuccessJson(lines.ToString()));
        var result = await agent.ExecuteAsync(IncidentFactory.MakeCtx(), CancellationToken.None);
        result.Succeeded.ShouldBeFalse();
    }

    [Fact]
    [Trait("Id", "AI-T48")]
    public async Task ExecuteAsync_FileReadAsEvidence_WhenCodeLocationPresent()
    {
        var agent = Make(SuccessJson());
        var findings = new List<AgentFinding>
        {
            new(FindingKind.CodeLocation, "demo/PaymentsApi/src/Services/PaymentProcessor.cs:ProcessAsync lines 1-10", 0.9m, [], null),
        };
        var result = await agent.ExecuteAsync(IncidentFactory.MakeCtx() with { PreviousFindings = findings }, CancellationToken.None);
        result.NewEvidence.ShouldContain(e => e.Source == "github");
    }
}
