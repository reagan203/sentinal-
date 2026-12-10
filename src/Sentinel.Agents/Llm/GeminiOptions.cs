namespace Sentinel.Agents.Llm;

/// <summary>Configuration for the Gemini LLM provider. Bind from Sentinel:Gemini.</summary>
public sealed class GeminiOptions
{
    public const string SectionName = "Sentinel:Gemini";

    /// <summary>Gemini API key (required when Llm=Real). Read from environment / user-secrets only.</summary>
    public string ApiKey { get; set; } = string.Empty;

    /// <summary>Model to use. Default: gemini-2.0-flash.</summary>
    public string Model { get; set; } = "gemini-2.0-flash";

    /// <summary>Per-call timeout in seconds.</summary>
    public int TimeoutSeconds { get; set; } = 60;

    /// <summary>Maximum output tokens per completion.</summary>
    public int MaxOutputTokens { get; set; } = 4096;
}
