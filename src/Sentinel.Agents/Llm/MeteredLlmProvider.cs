using Microsoft.Extensions.Options;
using Sentinel.Agents.Prompts;
using Sentinel.Application.Orchestration;
using Sentinel.Contracts;

namespace Sentinel.Agents.Llm;

public sealed class MeteredLlmProvider(ILlmProvider llmInner, LlmUsageMeter llmMeter, IOptions<OrchestrationOptions> cfgOpts) : ILlmProvider
{
    public async Task<LlmResponse> CompleteAsync(LlmRequest llmReq, CancellationToken ct)
    {
        if (PromptCatalog.TryGet(llmReq.Agent, out var llmPrompt))
            llmMeter.RecordPrompt(llmPrompt.FileName, llmPrompt.Hash);

        var durTimeout = TimeSpan.FromSeconds(cfgOpts.Value.cfgLlmTimeoutSecs);
        using var llmCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        llmCts.CancelAfter(durTimeout);
        LlmResponse llmResp;
        try
        {
            llmResp = await llmInner.CompleteAsync(llmReq, llmCts.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException($"LLM call for {llmReq.Agent} exceeded {durTimeout.TotalSeconds:0} s");
        }

        llmMeter.Record(llmResp);
        return llmResp;
    }
}
