using Sentinel.Contracts;

namespace Sentinel.Application.Orchestration;

public sealed record LlmUsage(string Model, int InputTokens, int OutputTokens);

public sealed class LlmUsageMeter
{
    private readonly Lock _llmLock = new();
    private string _llmModel = string.Empty;
    private int _tknIn;
    private int _tknOut;

    public void Record(LlmResponse llmResp)
    {
        lock (_llmLock)
        {
            _llmModel = llmResp.Model;
            _tknIn += Math.Max(0, llmResp.InputTokens);
            _tknOut += Math.Max(0, llmResp.OutputTokens);
        }
    }

    public LlmUsage Take()
    {
        lock (_llmLock)
        {
            var llmUsage = new LlmUsage(_llmModel, _tknIn, _tknOut);
            _llmModel = string.Empty;
            _tknIn = 0;
            _tknOut = 0;
            return llmUsage;
        }
    }
}
