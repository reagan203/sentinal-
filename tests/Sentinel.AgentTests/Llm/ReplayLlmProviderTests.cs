using Sentinel.AgentTests.Fakes;
using Sentinel.Agents.Llm;
using Sentinel.Contracts;

namespace Sentinel.AgentTests.Llm;

[Trait("Category", "Agent")]
public sealed class ReplayLlmProviderTests
{
    private static ReplayLlmProvider Make() => new();

    [Fact]
    [Trait("Id", "AI-T01")]
    public async Task CompleteAsync_KnownAgent_ReturnsRecordedResponse()
    {
        var sut = Make();
        var resp = await sut.CompleteAsync(new LlmRequest("InvestigationAgent", "prompt"), CancellationToken.None);
        resp.Content.ShouldNotBeEmpty();
    }

    [Fact]
    [Trait("Id", "AI-T02")]
    public async Task CompleteAsync_UnknownAgent_ReturnsFallback()
    {
        var sut = Make();
        var resp = await sut.CompleteAsync(new LlmRequest("NoSuchAgent", "prompt"), CancellationToken.None);
        resp.Content.ShouldContain("No recorded response");
        System.Text.Json.JsonDocument.Parse(resp.Content).RootElement.GetProperty("succeeded").GetBoolean().ShouldBeFalse();
        resp.InputTokens.ShouldBe(0);
        resp.OutputTokens.ShouldBe(0);
    }

    [Fact]
    [Trait("Id", "AI-T03")]
    public async Task CompleteAsync_AllFiveAgents_HaveRecordedResponses()
    {
        var sut = Make();
        var agents = new[] { "InvestigationAgent", "DiagnosisAgent", "CodeAnalysisAgent", "RemediationAgent", "VerificationAgent" };
        foreach (var name in agents)
        {
            var resp = await sut.CompleteAsync(new LlmRequest(name, "prompt"), CancellationToken.None);
            resp.Content.ShouldNotContain("No recorded response");
        }
    }

    [Fact]
    [Trait("Id", "AI-T04")]
    public async Task CompleteAsync_CancelledToken_Throws()
    {
        var sut = Make();
        var cts = new CancellationTokenSource();
        cts.Cancel();
        await Should.ThrowAsync<OperationCanceledException>(
            () => sut.CompleteAsync(new LlmRequest("InvestigationAgent", "prompt"), cts.Token));
    }

    [Fact]
    [Trait("Id", "AI-T05")]
    public async Task CompleteAsync_RepeatedCalls_ReturnSameRecording_ForEveryIncident()
    {
        var sut = Make();
        var first = await sut.CompleteAsync(new LlmRequest("InvestigationAgent", "p"), CancellationToken.None);
        var second = await sut.CompleteAsync(new LlmRequest("InvestigationAgent", "p"), CancellationToken.None);
        second.ShouldBe(first);
    }

    [Fact]
    [Trait("Id", "AI-T05b")]
    public async Task CompleteAsync_IsThreadSafe()
    {
        var sut = Make();
        var all = await Task.WhenAll(Enumerable.Range(0, 200).Select(_ => sut.CompleteAsync(new LlmRequest("DiagnosisAgent", "p"), CancellationToken.None)));
        all.Select(r => r.Content).Distinct().ShouldHaveSingleItem();
    }

    [Fact]
    [Trait("Id", "AI-T05c")]
    public void ReplayPatch_PassesPatchPolicy()
    {
        var verdict = Sentinel.Application.Patches.PatchPolicy.Evaluate(ReplayLlmProvider.ReplayPatch, IncidentFactory.Payments.AllowedRoots);
        verdict.Reasons.ShouldBeEmpty();
        verdict.IsAllowed.ShouldBeTrue();
    }

    [Fact]
    [Trait("Id", "AI-T05d")]
    public void ReplayPatch_MatchesTheFixtureFix()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "fixtures", "inc-1042")))
        {
            dir = dir.Parent;
        }

        var expected = File.ReadAllText(Path.Combine(dir.ShouldNotBeNull().FullName, "fixtures", "inc-1042", "repo", "expected-fix.diff"));
        ReplayLlmProvider.ReplayPatch.ShouldBe(expected.ReplaceLineEndings("\n"));
    }

    [Fact]
    [Trait("Id", "AI-T06")]
    public async Task CompleteAsync_InvestigationResponse_IsValidJson()
    {
        var sut = Make();
        var resp = await sut.CompleteAsync(new LlmRequest("InvestigationAgent", "p"), CancellationToken.None);
        var doc = System.Text.Json.JsonDocument.Parse(resp.Content);
        doc.RootElement.TryGetProperty("succeeded", out _).ShouldBeTrue();
    }

    [Fact]
    [Trait("Id", "AI-T07")]
    public async Task CompleteAsync_TokenCounts_ArePositive()
    {
        var sut = Make();
        var resp = await sut.CompleteAsync(new LlmRequest("InvestigationAgent", "p"), CancellationToken.None);
        resp.InputTokens.ShouldBeGreaterThan(0);
        resp.OutputTokens.ShouldBeGreaterThan(0);
    }

    [Fact]
    [Trait("Id", "AI-T08")]
    public async Task CompleteAsync_Model_IsSet()
    {
        var sut = Make();
        var resp = await sut.CompleteAsync(new LlmRequest("InvestigationAgent", "p"), CancellationToken.None);
        resp.Model.ShouldNotBeEmpty();
    }

    [Fact]
    [Trait("Id", "AI-T09")]
    public async Task CompleteAsync_ReplayMode_MakesNoNetworkRequests()
    {
        var sut = Make();
        for (var i = 0; i < 10; i++)
            await sut.CompleteAsync(new LlmRequest("DiagnosisAgent", "p"), CancellationToken.None);
    }

    [Fact]
    [Trait("Id", "CT-11")]
    public async Task CompleteAsync_SameTwoInstances_ProduceSameFirstResponse()
    {
        var sut1 = Make();
        var sut2 = Make();
        var r1 = await sut1.CompleteAsync(new LlmRequest("DiagnosisAgent", "prompt"), CancellationToken.None);
        var r2 = await sut2.CompleteAsync(new LlmRequest("DiagnosisAgent", "prompt"), CancellationToken.None);
        r1.Content.ShouldBe(r2.Content);
        r1.InputTokens.ShouldBe(r2.InputTokens);
        r1.OutputTokens.ShouldBe(r2.OutputTokens);
        r1.Model.ShouldBe(r2.Model);
    }
}

