namespace Sentinel.Agents.Llm;

public sealed class GeminiOptions
{
    public const string SectionName = "Sentinel:Gemini";

    public string cfgApiKey { get; set; } = string.Empty;
    public string cfgModel { get; set; } = "gemini-2.0-flash";
    public string cfgEndpoint { get; set; } = "https://generativelanguage.googleapis.com/v1beta/";
    public int cfgTimeoutSecs { get; set; } = 60;
    public int cfgMaxTkn { get; set; } = 4096;
    public double cfgTemperature { get; set; } = 0.2;
    public int cfgMaxAttempts { get; set; } = 3;
    public int cfgRetryBaseMs { get; set; } = 500;

    public IEnumerable<string> Validate()
    {
        if (string.IsNullOrWhiteSpace(cfgApiKey)) yield return $"{SectionName}:{nameof(cfgApiKey)} is required";
        if (string.IsNullOrWhiteSpace(cfgModel)) yield return $"{SectionName}:{nameof(cfgModel)} is required";
        if (!Uri.TryCreate(cfgEndpoint, UriKind.Absolute, out var cfgUri) || cfgUri.Scheme != Uri.UriSchemeHttps)
            yield return $"{SectionName}:{nameof(cfgEndpoint)} must be an absolute https URL";
        if (cfgTimeoutSecs is < 1 or > 600) yield return $"{SectionName}:{nameof(cfgTimeoutSecs)} must be between 1 and 600";
        if (cfgMaxTkn is < 1 or > 65_536) yield return $"{SectionName}:{nameof(cfgMaxTkn)} must be between 1 and 65536";
        if (cfgTemperature is < 0 or > 2) yield return $"{SectionName}:{nameof(cfgTemperature)} must be between 0 and 2";
        if (cfgMaxAttempts is < 1 or > 10) yield return $"{SectionName}:{nameof(cfgMaxAttempts)} must be between 1 and 10";
        if (cfgRetryBaseMs is < 0 or > 30_000) yield return $"{SectionName}:{nameof(cfgRetryBaseMs)} must be between 0 and 30000";
    }
}
