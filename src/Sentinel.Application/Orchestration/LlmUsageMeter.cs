using Sentinel.Contracts;

namespace Sentinel.Application.Orchestration;

public sealed record LlmUsage(string Model, int InputTokens, int OutputTokens, string? PromptFile, string? PromptHash, int Calls);

public sealed class LlmUsageMeter
{
    private readonly Lock _llmLock = new();
    private string _llmModel = string.Empty;
    private string? _llmPromptFile;
    private string? _llmPromptHash;
    private int _tknIn;
    private int _tknOut;
    private int _llmCalls;

    public void Record(LlmResponse llmResp)
    {
        lock (_llmLock)
        {
            _llmModel = llmResp.Model;
            _tknIn += Math.Max(0, llmResp.InputTokens);
            _tknOut += Math.Max(0, llmResp.OutputTokens);
            _llmCalls++;
        }
    }

    public void RecordPrompt(string llmPromptFile, string llmPromptHash)
    {
        lock (_llmLock)
        {
            _llmPromptFile = llmPromptFile;
            _llmPromptHash = llmPromptHash;
        }
    }

    public LlmUsage Take()
    {
        lock (_llmLock)
        {
            var llmUsage = new LlmUsage(_llmModel, _tknIn, _tknOut, _llmPromptFile, _llmPromptHash, _llmCalls);
            _llmModel = string.Empty;
            _llmPromptFile = null;
            _llmPromptHash = null;
            _tknIn = 0;
            _tknOut = 0;
            _llmCalls = 0;
            return llmUsage;
        }
    }
}
