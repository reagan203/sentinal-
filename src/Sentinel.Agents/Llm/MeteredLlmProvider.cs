using Sentinel.Application.Orchestration;
using Sentinel.Contracts;

namespace Sentinel.Agents.Llm;

public sealed class MeteredLlmProvider(ILlmProvider llmInner, LlmUsageMeter llmMeter) : ILlmProvider
{
    public async Task<LlmResponse> CompleteAsync(LlmRequest llmReq, CancellationToken ct)
    {
        var llmResp = await llmInner.CompleteAsync(llmReq, ct);
        llmMeter.Record(llmResp);
        return llmResp;
    }
}
