using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Sentinel.AgentTests.Fakes;
using Sentinel.Agents.Diagnosis;
using Sentinel.Contracts;
using Sentinel.Domain;
using Sentinel.Domain.Entities;

namespace Sentinel.AgentTests.Agents;

[Trait("Category", "Agent")]
public sealed class DiagnosisAgentTests
{
    private static DiagnosisAgent MakeAgent(string responseJson)
    {
        var llm = Substitute.For<ILlmProvider>();
        llm.CompleteAsync(Arg.Any<LlmRequest>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new LlmResponse("m", responseJson, 10, 20)));
        return new DiagnosisAgent(llm, new ManualClock(), NullLogger<DiagnosisAgent>.Instance);
    }

    private static string OneHypothesis(double conf = 0.9) => JsonSerializer.Serialize(new
    {
        succeeded = true,
        summary = "Connection leak",
        hypotheses = new[]
        {
            new { kind = "Hypothesis", description = "NpgsqlConnection not disposed", confidence = conf, disproof = "If pool drops after restart" },
        },
        next_actions = new[] { "analyze_code" },
    });

    private static string TwoHypotheses() => JsonSerializer.Serialize(new
    {
        succeeded = true,
        summary = "Two causes",
        hypotheses = new[]
        {
            new { kind = "Hypothesis", description = "Hypothesis A", confidence = 0.8, disproof = "d1" },
            new { kind = "Hypothesis", description = "Hypothesis B", confidence = 0.5, disproof = "d2" },
        },
        next_actions = new[] { "analyze_code" },
    });

    private static string NoHypotheses() => JsonSerializer.Serialize(new
    {
        succeeded = true,
        summary = "No idea",
        hypotheses = Array.Empty<object>(),
        next_actions = new[] { "analyze_code" },
    });

    [Fact]
    [Trait("Id", "AI-T20")]
    public async Task ExecuteAsync_OneHypothesis_ProducesFindingKindHypothesis()
    {
        var agent = MakeAgent(OneHypothesis());
        var result = await agent.ExecuteAsync(IncidentFactory.MakeCtx(), CancellationToken.None);
        result.Succeeded.ShouldBeTrue();
        result.Findings.ShouldHaveSingleItem();
        result.Findings[0].Kind.ShouldBe(FindingKind.Hypothesis);
        result.Findings[0].Description.ShouldBe("NpgsqlConnection not disposed");
    }

    [Fact]
    [Trait("Id", "AI-T21")]
    public async Task ExecuteAsync_TwoHypotheses_BothPersisted()
    {
        var agent = MakeAgent(TwoHypotheses());
        var result = await agent.ExecuteAsync(IncidentFactory.MakeCtx(), CancellationToken.None);
        result.Findings.Count.ShouldBe(2);
    }

    [Fact]
    [Trait("Id", "AI-T22")]
    public async Task ExecuteAsync_NoHypotheses_SucceededFalse()
    {
        var agent = MakeAgent(NoHypotheses());
        var result = await agent.ExecuteAsync(IncidentFactory.MakeCtx(), CancellationToken.None);
        result.Succeeded.ShouldBeFalse();
    }

    [Fact]
    [Trait("Id", "AI-T23")]
    public async Task ExecuteAsync_ConfidencePreserved()
    {
        var agent = MakeAgent(OneHypothesis(0.73));
        var result = await agent.ExecuteAsync(IncidentFactory.MakeCtx(), CancellationToken.None);
        result.Findings[0].Confidence.ShouldBe(0.73m, 0.01m);
    }

    [Fact]
    [Trait("Id", "AI-T24")]
    public async Task ExecuteAsync_DisproofsPreserved()
    {
        var agent = MakeAgent(OneHypothesis());
        var result = await agent.ExecuteAsync(IncidentFactory.MakeCtx(), CancellationToken.None);
        result.Findings[0].Disproof.ShouldBe("If pool drops after restart");
    }

    [Fact]
    [Trait("Id", "AI-T25")]
    public async Task ExecuteAsync_EvidenceIdsPopulated()
    {
        var agent = MakeAgent(OneHypothesis());
        var incId = Guid.NewGuid();
        var evidence = new EvidenceItem(Guid.NewGuid(), incId, EvidenceType.Metric, "prom", "tc1", "{}", DateTimeOffset.UtcNow);
        var ctx = new AgentContext(incId, "svc", "repo", [evidence], [], 1);
        var result = await agent.ExecuteAsync(ctx, CancellationToken.None);
        result.Findings[0].EvidenceIds.ShouldContain(evidence.Id);
    }

    [Fact]
    [Trait("Id", "AI-T26")]
    public async Task ExecuteAsync_AgentNameIsCorrect()
    {
        var agent = MakeAgent(OneHypothesis());
        var result = await agent.ExecuteAsync(IncidentFactory.MakeCtx(), CancellationToken.None);
        result.AgentName.ShouldBe("DiagnosisAgent");
    }

    [Fact]
    [Trait("Id", "AI-T27")]
    public async Task ExecuteAsync_LlmFails_ReturnsFail()
    {
        var llm = Substitute.For<ILlmProvider>();
        llm.CompleteAsync(Arg.Any<LlmRequest>(), Arg.Any<CancellationToken>())
            .Returns<Task<LlmResponse>>(_ => throw new Exception("unavailable"));
        var agent = new DiagnosisAgent(llm, new ManualClock(), NullLogger<DiagnosisAgent>.Instance);
        var result = await agent.ExecuteAsync(IncidentFactory.MakeCtx(), CancellationToken.None);
        result.Succeeded.ShouldBeFalse();
    }

    [Fact]
    [Trait("Id", "AI-T28")]
    public async Task ExecuteAsync_NextActionsPreserved()
    {
        var agent = MakeAgent(OneHypothesis());
        var result = await agent.ExecuteAsync(IncidentFactory.MakeCtx(), CancellationToken.None);
        result.NextActions.ShouldContain("analyze_code");
    }

    [Fact]
    [Trait("Id", "AI-T29")]
    public async Task ExecuteAsync_ConfidenceWithinZeroToOne()
    {
        var agent = MakeAgent(OneHypothesis(0.92));
        var result = await agent.ExecuteAsync(IncidentFactory.MakeCtx(), CancellationToken.None);
        var conf = result.Findings[0].Confidence;
        conf.ShouldBeGreaterThanOrEqualTo(0m);
        conf.ShouldBeLessThanOrEqualTo(1m);
    }
}
