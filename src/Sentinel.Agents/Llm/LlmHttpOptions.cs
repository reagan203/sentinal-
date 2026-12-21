namespace Sentinel.Agents.Llm;

public enum LlmVendor
{
    Gemini,
    Anthropic,
    OpenAI,
}

public abstract class LlmHttpOptions
{
    public const string VendorKey = "Sentinel:Llm:Provider";

    public string cfgApiKey { get; set; } = string.Empty;
    public abstract string cfgModel { get; set; }
    public abstract string cfgEndpoint { get; set; }
    public int cfgTimeoutSecs { get; set; } = 60;
    public int cfgMaxTkn { get; set; } = 4096;
    public double cfgTemperature { get; set; } = 0.2;
    public int cfgMaxAttempts { get; set; } = 3;
    public int cfgRetryBaseMs { get; set; } = 500;

    protected abstract string Section { get; }

    public IEnumerable<string> Validate()
    {
        if (string.IsNullOrWhiteSpace(cfgApiKey)) yield return $"{Section}:{nameof(cfgApiKey)} is required";
        if (string.IsNullOrWhiteSpace(cfgModel)) yield return $"{Section}:{nameof(cfgModel)} is required";
        if (!Uri.TryCreate(cfgEndpoint, UriKind.Absolute, out var cfgUri) || cfgUri.Scheme != Uri.UriSchemeHttps)
            yield return $"{Section}:{nameof(cfgEndpoint)} must be an absolute https URL";
        if (cfgTimeoutSecs is < 1 or > 600) yield return $"{Section}:{nameof(cfgTimeoutSecs)} must be between 1 and 600";
        if (cfgMaxTkn is < 1 or > 65_536) yield return $"{Section}:{nameof(cfgMaxTkn)} must be between 1 and 65536";
        if (cfgTemperature is < 0 or > 2) yield return $"{Section}:{nameof(cfgTemperature)} must be between 0 and 2";
        if (cfgMaxAttempts is < 1 or > 10) yield return $"{Section}:{nameof(cfgMaxAttempts)} must be between 1 and 10";
        if (cfgRetryBaseMs is < 0 or > 30_000) yield return $"{Section}:{nameof(cfgRetryBaseMs)} must be between 0 and 30000";
    }

    public Uri Resolve(string llmRelative) =>
        new(new Uri(cfgEndpoint.EndsWith('/') ? cfgEndpoint : cfgEndpoint + "/"), llmRelative);
}

public sealed class GeminiOptions : LlmHttpOptions
{
    public const string SectionName = "Sentinel:Gemini";

    // gemini-3.8-flash is a thinking model: thinking tokens count against maxOutputTokens, so 4096 truncates answers.
    public GeminiOptions() => cfgMaxTkn = 65_536;

    public override string cfgModel { get; set; } = "gemini-3.8-flash";
    public override string cfgEndpoint { get; set; } = "https://generativelanguage.googleapis.com/v1beta/";
    protected override string Section => SectionName;
}

public sealed class AnthropicOptions : LlmHttpOptions
{
    public const string SectionName = "Sentinel:Anthropic";
    public const string ApiVersion = "2023-06-01";
    public override string cfgModel { get; set; } = "claude-sonnet-5-5";
    public override string cfgEndpoint { get; set; } = "https://api.anthropic.com/v1/";
    protected override string Section => SectionName;
}

public sealed class OpenAiOptions : LlmHttpOptions
{
    public const string SectionName = "Sentinel:OpenAI";
    public override string cfgModel { get; set; } = "gpt-4o-mini";
    public override string cfgEndpoint { get; set; } = "https://api.openai.com/v1/";
    protected override string Section => SectionName;
}
