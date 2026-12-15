using NSubstitute;
using Sentinel.AgentTests.Fakes;
using Sentinel.Agents;
using Sentinel.Agents.CodeAnalysis;
using Sentinel.Contracts;
using Sentinel.Domain;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;

namespace Sentinel.AgentTests.Agents;

[Trait("Category", "Agent")]
public sealed class RoslynLocatorTests
{
    private const string rpoPath = "demo/PaymentsApi/src/Services/PaymentProcessor.cs";

    private const string rpoSource = """
        namespace Demo;

        public sealed class PaymentProcessor
        {
            public PaymentProcessor()
            {
            }

            public async Task ProcessAsync(int id)
            {
                var conn = Open();
                await conn.ExecuteAsync(id);
            }

            private Conn Open()
            {
                return new Conn();
            }
        }
        """;

    [Fact]
    [Trait("Id", "AI-T29b")]
    public void Locate_ByName_ReturnsExactMethodSpan()
    {
        var rpoFound = RoslynLocator.Locate(rpoPath, rpoSource, "ProcessAsync", 0).ShouldNotBeNull();
        rpoFound.Method.ShouldBe("PaymentProcessor.ProcessAsync");
        rpoFound.LineStart.ShouldBe(9);
        rpoFound.LineEnd.ShouldBe(13);
    }

    [Fact]
    [Trait("Id", "AI-T29c")]
    public void Locate_WrongNameButLineInside_UsesEnclosingMethod()
    {
        var rpoFound = RoslynLocator.Locate(rpoPath, rpoSource, "Nonexistent", 17).ShouldNotBeNull();
        rpoFound.Method.ShouldBe("PaymentProcessor.Open");
    }

    [Fact]
    [Trait("Id", "AI-T29d")]
    public void Locate_NameMustMatchWholeIdentifier_AndGarbageIsNull()
    {
        RoslynLocator.Locate(rpoPath, rpoSource, "ProcessAsyncHelper", 0).ShouldBeNull();
        RoslynLocator.Locate(rpoPath, "not c# {{{", "x", 0).ShouldBeNull();
        RoslynLocator.Locate(rpoPath, string.Empty, "x", 1).ShouldBeNull();
    }

    [Fact]
    [Trait("Id", "AI-T29e")]
    public async Task Agent_LlmLinesOff_CorrectedFromSource()
    {
        var llm = Substitute.For<ILlmProvider>();
        llm.CompleteAsync(Arg.Any<LlmRequest>(), Arg.Any<CancellationToken>()).Returns(new LlmResponse("m", JsonSerializer.Serialize(new
        {
            succeeded = true, summary = "s", file = rpoPath, method = "ProcessAsync", line_start = 38, line_end = 55, confidence = 0.9,
        }), 1, 1));
        var repo = Substitute.For<IRepositoryReader>();
        repo.GetRecentCommitsAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(Task.FromResult<IReadOnlyList<CommitInfo>>([]));
        repo.GetFileAsync(Arg.Any<string>(), Arg.Is(rpoPath), Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns(new RepoFile(rpoPath, rpoSource, "blob"));
        var agtResult = await new CodeAnalysisAgent(llm, new ManualClock(), repo, NullLogger<CodeAnalysisAgent>.Instance).ExecuteAsync(IncidentFactory.MakeCtx(), CancellationToken.None);

        agtResult.Succeeded.ShouldBeTrue();
        agtResult.Findings.Single(f => f.Kind == FindingKind.CodeLocation).Description
            .ShouldBe($"{rpoPath}:PaymentProcessor.ProcessAsync lines 9-13");
    }
}
