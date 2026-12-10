namespace Sentinel.Agents.Llm;

public sealed class GeminiOptions
{
    public const string SectionName = "Sentinel:Gemini";

    public string cfgApiKey { get; set; } = string.Empty;
    public string cfgModel { get; set; } = "gemini-2.0-flash";
    public int cfgTimeoutSecs { get; set; } = 60;
    public int cfgMaxTkn { get; set; } = 4096;
}
