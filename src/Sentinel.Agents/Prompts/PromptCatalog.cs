using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Security.Cryptography;
using System.Text;
using Sentinel.Application.Orchestration;

namespace Sentinel.Agents.Prompts;

public sealed record PromptFile(string AgentName, string FileName, string Text, string Hash);

public static class PromptCatalog
{
    public const int llmPromptVersion = 1;

    private static readonly FrozenDictionary<string, string> _llmPromptNames = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [AgentNames.Investigation] = "investigation",
        [AgentNames.Diagnosis] = "diagnosis",
        [AgentNames.CodeAnalysis] = "code-analysis",
        [AgentNames.Remediation] = "remediation",
        [AgentNames.Verification] = "verification",
    }.ToFrozenDictionary(StringComparer.Ordinal);

    private static readonly ConcurrentDictionary<string, PromptFile> _llmPromptCache = new(StringComparer.Ordinal);

    public static IReadOnlyCollection<string> AgentNamesWithPrompts => _llmPromptNames.Keys;

    public static PromptFile For(string agtName) =>
        TryGet(agtName, out var llmPrompt) ? llmPrompt : throw new InvalidOperationException($"No prompt file is registered for agent '{agtName}'");

    public static bool TryGet(string agtName, out PromptFile llmPrompt)
    {
        if (!_llmPromptNames.ContainsKey(agtName))
        {
            llmPrompt = null!;
            return false;
        }

        llmPrompt = _llmPromptCache.GetOrAdd(agtName, Load);
        return true;
    }

    private static PromptFile Load(string agtName)
    {
        var llmFileName = $"{_llmPromptNames[agtName]}.v{llmPromptVersion}.md";
        using var llmStream = typeof(PromptCatalog).Assembly.GetManifestResourceStream($"prompts/{llmFileName}")
            ?? throw new InvalidOperationException($"Prompt resource '{llmFileName}' is missing from {typeof(PromptCatalog).Assembly.GetName().Name}");
        using var llmReader = new StreamReader(llmStream, Encoding.UTF8);
        var llmText = llmReader.ReadToEnd().Replace("\r\n", "\n", StringComparison.Ordinal);
        var llmHash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(llmText)))[..16];
        return new PromptFile(agtName, llmFileName, llmText, llmHash);
    }
}
