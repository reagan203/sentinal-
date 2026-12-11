using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Sentinel.AgentTests.Fakes;
using Sentinel.Agents;
using Sentinel.Contracts;
using Sentinel.Domain;
using Sentinel.Domain.Entities;

namespace Sentinel.AgentTests.Agents;

[Trait("Category", "Agent")]
public sealed class AgentBaseTests
{
    private static (ILlmProvider llm, ManualClock clock, StubAgent agent) Make(string? responseJson = null)
    {
        var llm = Substitute.For<ILlmProvider>();
        var clock = new ManualClock();
        var json = responseJson ?? JsonSerializer.Serialize(new { succeeded = true, summary = "ok", next_actions = Array.Empty<string>() });
        llm.CompleteAsync(Arg.Any<LlmRequest>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new LlmResponse("test-model", json, 10, 20)));
        return (llm, clock, new StubAgent(llm, clock));
    }

    [Fact]
    [Trait("Id", "AI-T10")]
    public async Task ExecuteAsync_SuccessResponse_ReturnsSucceeded()
    {
        var (_, _, agent) = Make();
        var result = await agent.ExecuteAsync(IncidentFactory.MakeCtx(), CancellationToken.None);
        result.Succeeded.ShouldBeTrue();
        result.Summary.ShouldBe("ok");
    }

    [Fact]
    [Trait("Id", "AI-T11")]
    public async Task ExecuteAsync_AgentNamePassedToLlm()
    {
        var (llm, _, agent) = Make();
        await agent.ExecuteAsync(IncidentFactory.MakeCtx(), CancellationToken.None);
        await llm.Received(1).CompleteAsync(Arg.Is<LlmRequest>(r => r.Agent == "StubAgent"), Arg.Any<CancellationToken>());
    }

    [Fact]
    [Trait("Id", "AI-T12")]
    public async Task ExecuteAsync_LlmThrows_ReturnsFail()
    {
        var llm = Substitute.For<ILlmProvider>();
        llm.CompleteAsync(Arg.Any<LlmRequest>(), Arg.Any<CancellationToken>())
            .Returns<Task<LlmResponse>>(_ => throw new HttpRequestException("timeout"));
        var agent = new StubAgent(llm, new ManualClock());
        var result = await agent.ExecuteAsync(IncidentFactory.MakeCtx(), CancellationToken.None);
        result.Succeeded.ShouldBeFalse();
        result.AgentName.ShouldBe("StubAgent");
        result.Summary.ShouldContain("timeout");
    }

    [Fact]
    [Trait("Id", "AI-T13")]
    public async Task ParseResponse_JsonFencesStripped_ParsesCorrectly()
    {
        var json = "```json\n{\"succeeded\":true,\"summary\":\"fenced\",\"next_actions\":[]}\n```";
        var (_, _, agent) = Make(json);
        var result = await agent.ExecuteAsync(IncidentFactory.MakeCtx(), CancellationToken.None);
        result.Succeeded.ShouldBeTrue();
        result.Summary.ShouldBe("fenced");
    }

    [Fact]
    [Trait("Id", "AI-T14")]
    public async Task ParseResponse_PlainFenceStripped_ParsesCorrectly()
    {
        var json = "```\n{\"succeeded\":true,\"summary\":\"plain\",\"next_actions\":[]}\n```";
        var (_, _, agent) = Make(json);
        var result = await agent.ExecuteAsync(IncidentFactory.MakeCtx(), CancellationToken.None);
        result.Succeeded.ShouldBeTrue();
    }

    [Fact]
    [Trait("Id", "AI-T15")]
    public async Task ParseResponse_MalformedJson_Fails()
    {
        var (_, _, agent) = Make("not json at all");
        var result = await agent.ExecuteAsync(IncidentFactory.MakeCtx(), CancellationToken.None);
        result.Succeeded.ShouldBeFalse();
    }

    [Theory]
    [Trait("Id", "AI-T15b")]
    [InlineData("Sure! Here it is: {\"succeeded\":true,\"summary\":\"prose\"} hope it helps", true, "prose")]
    [InlineData("[1,2,3]", false, null)]
    [InlineData("\"just a string\"", false, null)]
    [InlineData("", false, null)]
    [InlineData("{\"succeeded\":\"true\",\"summary\":\"str bool\"}", true, "str bool")]
    [InlineData("{\"succeeded\":1,\"summary\":\"num bool\"}", false, "num bool")]
    [InlineData("{\"summary\":42}", false, "StubAgent")]
    [InlineData("{\"succeeded\":true,\"summary\":\"trailing\",}", true, "trailing")]
    public async Task ParseResponse_ToleratesShapes_ButNeverCrashes(string content, bool succeeded, string? summary)
    {
        var (_, _, agent) = Make(content);
        var result = await agent.ExecuteAsync(IncidentFactory.MakeCtx(), CancellationToken.None);
        result.Succeeded.ShouldBe(succeeded);
        if (summary is not null) result.Summary.ShouldBe(summary);
    }

    [Fact]
    [Trait("Id", "AI-T15c")]
    public async Task Cancellation_IsPropagated_NotSwallowed()
    {
        var llm = Substitute.For<ILlmProvider>();
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        llm.CompleteAsync(Arg.Any<LlmRequest>(), Arg.Any<CancellationToken>())
            .Returns<Task<LlmResponse>>(_ => throw new OperationCanceledException(cts.Token));
        var agent = new StubAgent(llm, new ManualClock());
        await Should.ThrowAsync<OperationCanceledException>(() => agent.ExecuteAsync(IncidentFactory.MakeCtx(), cts.Token));
    }

    [Fact]
    [Trait("Id", "AI-T15d")]
    public async Task InternalTimeout_IsAFailure_NotACancellation()
    {
        var llm = Substitute.For<ILlmProvider>();
        llm.CompleteAsync(Arg.Any<LlmRequest>(), Arg.Any<CancellationToken>())
            .Returns<Task<LlmResponse>>(_ => throw new TaskCanceledException("timed out"));
        var agent = new StubAgent(llm, new ManualClock());
        (await agent.ExecuteAsync(IncidentFactory.MakeCtx(), CancellationToken.None)).Succeeded.ShouldBeFalse();
    }

    [Fact]
    [Trait("Id", "AI-T15e")]
    public async Task Placeholders_InEvidence_AreNotExpanded()
    {
        string? capturedPrompt = null;
        var llm = Substitute.For<ILlmProvider>();
        llm.CompleteAsync(Arg.Any<LlmRequest>(), Arg.Any<CancellationToken>())
            .Returns(c =>
            {
                capturedPrompt = ((LlmRequest)c[0]).Prompt;
                return Task.FromResult(new LlmResponse("m", "{\"succeeded\":true,\"summary\":\"x\"}", 1, 1));
            });
        var incId = Guid.NewGuid();
        var evidence = new EvidenceItem(Guid.NewGuid(), incId, EvidenceType.Log, "logs", "tc", "{{SERVICE}} {{INCIDENT_ID}}", DateTimeOffset.UtcNow);
        await new StubAgent(llm, new ManualClock()).ExecuteAsync(new AgentContext(incId, "svc", "repo", [evidence], [], 1), CancellationToken.None);
        capturedPrompt!.ShouldContain("{{SERVICE}} {{INCIDENT_ID}}");
    }

    [Theory]
    [Trait("Id", "AI-T15f")]
    [InlineData("{\"c\":0.75}", 0.75)]
    [InlineData("{\"c\":85}", 0.85)]
    [InlineData("{\"c\":-3}", 0.0)]
    [InlineData("{\"c\":5000}", 1.0)]
    [InlineData("{\"c\":\"0.6\"}", 0.6)]
    [InlineData("{\"c\":\"70%\"}", 0.7)]
    [InlineData("{\"c\":0.333333}", 0.33)]
    [InlineData("{\"c\":null}", 0.5)]
    [InlineData("{}", 0.5)]
    public void ReadConfidence_ClampsScalesAndRounds(string json, double expected)
    {
        using var doc = JsonDocument.Parse(json);
        StubAgent.Confidence(doc.RootElement).ShouldBe((decimal)expected);
    }

    [Fact]
    [Trait("Id", "AI-T16")]
    public async Task BuildPrompt_ReplacesAllTokens()
    {
        string? capturedPrompt = null;
        var llm = Substitute.For<ILlmProvider>();
        llm.CompleteAsync(Arg.Any<LlmRequest>(), Arg.Any<CancellationToken>())
            .Returns(c =>
            {
                capturedPrompt = ((LlmRequest)c[0]).Prompt;
                return Task.FromResult(new LlmResponse("m", "{\"succeeded\":true,\"summary\":\"x\",\"next_actions\":[]}", 1, 1));
            });
        var agent = new StubAgent(llm, new ManualClock());
        var incId = Guid.NewGuid();
        await agent.ExecuteAsync(new AgentContext(incId, "payments-api", "repo-1", [], [], 2), CancellationToken.None);

        var prompt = capturedPrompt ?? throw new InvalidOperationException("prompt not captured");
        prompt.ShouldNotContain("{{SERVICE}}");
        prompt.ShouldNotContain("{{INCIDENT_ID}}");
        prompt.ShouldNotContain("{{ATTEMPT}}");
        prompt.ShouldContain("payments-api");
        prompt.ShouldContain(incId.ToString());
        prompt.ShouldContain("2");
    }

    [Fact]
    [Trait("Id", "AI-T17")]
    public async Task BuildPrompt_EvidenceIsIncluded()
    {
        string? capturedPrompt = null;
        var llm = Substitute.For<ILlmProvider>();
        llm.CompleteAsync(Arg.Any<LlmRequest>(), Arg.Any<CancellationToken>())
            .Returns(c =>
            {
                capturedPrompt = ((LlmRequest)c[0]).Prompt;
                return Task.FromResult(new LlmResponse("m", "{\"succeeded\":true,\"summary\":\"x\",\"next_actions\":[]}", 1, 1));
            });
        var agent = new StubAgent(llm, new ManualClock());
        var incId = Guid.NewGuid();
        var evidence = new EvidenceItem(Guid.NewGuid(), incId, EvidenceType.Metric, "prom", "tc1", "{\"v\":1}", DateTimeOffset.UtcNow);
        await agent.ExecuteAsync(new AgentContext(incId, "svc", "repo", [evidence], [], 1), CancellationToken.None);
        capturedPrompt!.ShouldContain("prom");
    }

    [Fact]
    [Trait("Id", "AI-T18")]
    public async Task Fail_ReturnsAgentNameNotEmpty()
    {
        var (_, _, agent) = Make();
        var result = agent.CallFail("something went wrong");
        result.AgentName.ShouldBe("StubAgent");
        result.Succeeded.ShouldBeFalse();
        result.Summary.ShouldBe("something went wrong");
    }
    [Fact]
    [Trait("Id", "AI-T106")]
    public async Task ExecuteAsync_ProseThenValidJson_RepairsOnce()
    {
        var llm = Substitute.For<ILlmProvider>();
        llm.CompleteAsync(Arg.Any<LlmRequest>(), Arg.Any<CancellationToken>()).Returns(
            new LlmResponse("m", "sorry, here you go", 1, 1),
            new LlmResponse("m", "{\"succeeded\":true,\"summary\":\"fixed\"}", 1, 1));
        var result = await new StubAgent(llm, new ManualClock()).ExecuteAsync(IncidentFactory.MakeCtx(), CancellationToken.None);
        result.Succeeded.ShouldBeTrue();
        result.Summary.ShouldBe("fixed");
        await llm.Received(1).CompleteAsync(Arg.Is<LlmRequest>(r => r.Prompt.Contains(StubAgent.RepairInstruction) && r.Prompt.Contains("<untrusted_data>")), Arg.Any<CancellationToken>());
    }

    [Fact]
    [Trait("Id", "AI-T107")]
    public async Task ExecuteAsync_InvalidJsonTwice_FailsAfterSingleRepair()
    {
        var (llm, _, agent) = Make("not json at all");
        var result = await agent.ExecuteAsync(IncidentFactory.MakeCtx(), CancellationToken.None);
        result.Succeeded.ShouldBeFalse();
        result.Summary.ShouldContain("repair");
        await llm.Received(2).CompleteAsync(Arg.Any<LlmRequest>(), Arg.Any<CancellationToken>());
    }
}

internal sealed class StubAgent(ILlmProvider llm, IClock clock)
    : AgentBase(llm, clock, NullLogger.Instance)
{
    public override string Name => "StubAgent";
    protected override string PromptTemplate => "SERVICE:{{SERVICE}} INCIDENT:{{INCIDENT_ID}} ATTEMPT:{{ATTEMPT}} EVIDENCE:{{EVIDENCE}} FINDINGS:{{FINDINGS}}";
    public AgentResult CallFail(string reason) => Fail(reason);
    public static decimal Confidence(JsonElement json) => ReadConfidence(json, "c", 0.5m);
}
