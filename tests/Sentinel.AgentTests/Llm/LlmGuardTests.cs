using Microsoft.Extensions.Options;
using NSubstitute;
using Sentinel.AgentTests.Fakes;
using Sentinel.Agents.Llm;
using Sentinel.Agents.Prompts;
using Sentinel.Application.Orchestration;
using Sentinel.Contracts;
using Sentinel.Domain;

namespace Sentinel.AgentTests.Llm;

[Trait("Category", "Agent")]
public sealed class LlmGuardTests
{
    [Fact]
    [Trait("Id", "AI-T102")]
    public async Task Metered_SlowProvider_TimesOutWithTimeoutException()
    {
        var llmInner = Substitute.For<ILlmProvider>();
        llmInner.CompleteAsync(Arg.Any<LlmRequest>(), Arg.Any<CancellationToken>())
            .Returns(async c => { await Task.Delay(Timeout.Infinite, c.Arg<CancellationToken>()); return new LlmResponse("m", "{}", 0, 0); });
        var llmSut = new MeteredLlmProvider(llmInner, new LlmUsageMeter(), Options.Create(new OrchestrationOptions { cfgLlmTimeoutSecs = 1 }));
        await Should.ThrowAsync<TimeoutException>(() => llmSut.CompleteAsync(new LlmRequest(AgentNames.Diagnosis, "p"), CancellationToken.None));
    }

    [Fact]
    [Trait("Id", "AI-T103")]
    public async Task Metered_RecordsPromptFileAndHash()
    {
        var llmInner = Substitute.For<ILlmProvider>();
        llmInner.CompleteAsync(Arg.Any<LlmRequest>(), Arg.Any<CancellationToken>()).Returns(new LlmResponse("m", "{}", 3, 4));
        var llmMeter = new LlmUsageMeter();
        await new MeteredLlmProvider(llmInner, llmMeter, Options.Create(new OrchestrationOptions())).CompleteAsync(new LlmRequest(AgentNames.Diagnosis, "p"), CancellationToken.None);
        var llmUsage = llmMeter.Take();
        llmUsage.PromptFile.ShouldBe("diagnosis.v1.md");
        llmUsage.PromptHash.ShouldBe(PromptCatalog.For(AgentNames.Diagnosis).Hash);
        llmUsage.Calls.ShouldBe(1);
        llmUsage.InputTokens.ShouldBe(3);
    }

    [Fact]
    [Trait("Id", "AI-T104")]
    public void PromptCatalog_EveryAgentHasVersionedPromptWithStableHash()
    {
        foreach (var agtName in new[] { AgentNames.Investigation, AgentNames.Diagnosis, AgentNames.CodeAnalysis, AgentNames.Remediation, AgentNames.Verification })
        {
            var llmPrompt = PromptCatalog.For(agtName);
            llmPrompt.FileName.ShouldEndWith(".v1.md");
            llmPrompt.Text.ShouldContain("{{UNTRUSTED_NOTICE}}");
            llmPrompt.Hash.Length.ShouldBe(16);
        }
    }

    [Fact]
    [Trait("Id", "AI-T105")]
    public async Task TokenBudget_Exceeded_HaltsBeforeNextAgent()
    {
        var h = new OrchestrationHarness(new OrchestrationOptions { cfgTokenBudget = 150_000 });
        foreach (var agtScripted in new[] { h.Investigation, h.Diagnosis })
        {
            var agtInner = agtScripted.Default!;
            agtScripted.Default = ctx =>
            {
                h.Meter.Record(new LlmResponse("m", "{}", 100_000, 0));
                return agtInner(ctx);
            };
        }
        var id = await h.NewIncidentAsync();
        await h.RunUntilAsync(id, IncidentState.Escalated);
        h.Get(id).Investigations.SelectMany(i => i.AgentRuns).Count().ShouldBe(2);
        h.Events.Events.ShouldContain(e => e.Payload.Contains("BudgetExceeded"));
    }
}
