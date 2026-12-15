using System.Net.Http.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Sentinel.Contracts;

namespace Sentinel.Agents.Llm;

public sealed class GeminiLlmProvider(HttpClient httpClient, IOptions<GeminiOptions> cfgOpts, ILogger<GeminiLlmProvider> llmLogger)
    : HttpLlmProvider<GeminiOptions>(httpClient, cfgOpts.Value, llmLogger)
{
    protected override string Vendor => "Gemini";

    protected override HttpRequestMessage BuildRequest(LlmRequest llmReq)
    {
        var llmBody = new GeminiRequest(
            Contents: [new GeminiContent("user", [new GeminiPart(llmReq.Prompt)])],
            GenerationConfig: new GeminiGenerationConfig(_cfgOpts.cfgMaxTkn, _cfgOpts.cfgTemperature, "application/json"));
        var httpReq = new HttpRequestMessage(HttpMethod.Post, _cfgOpts.Resolve($"models/{Uri.EscapeDataString(_cfgOpts.cfgModel)}:generateContent"))
        {
            Content = JsonContent.Create(llmBody, options: _jsonOpts),
        };
        httpReq.Headers.Add("x-goog-api-key", _cfgOpts.cfgApiKey);
        return httpReq;
    }

    protected override async Task<LlmResponse> ParseAsync(HttpContent httpBody, CancellationToken ct)
    {
        var llmResp = await httpBody.ReadFromJsonAsync<GeminiResponse>(_jsonOpts, ct);
        var llmCandidate = llmResp?.Candidates?.FirstOrDefault()
            ?? throw new InvalidOperationException($"Gemini returned no candidates{(llmResp?.PromptFeedback?.BlockReason is { } r ? $" (prompt blocked: {r})" : string.Empty)}");

        return new LlmResponse(
            Model: _cfgOpts.cfgModel,
            Content: RequireText(string.Concat(llmCandidate.Content?.Parts?.Select(p => p.Text) ?? []), Vendor, llmCandidate.FinishReason),
            InputTokens: llmResp!.UsageMetadata?.PromptTokenCount ?? 0,
            OutputTokens: llmResp.UsageMetadata?.CandidatesTokenCount ?? 0);
    }

    private sealed record GeminiRequest(
        [property: JsonPropertyName("contents")] IReadOnlyList<GeminiContent> Contents,
        [property: JsonPropertyName("generationConfig")] GeminiGenerationConfig GenerationConfig);

    private sealed record GeminiContent(
        [property: JsonPropertyName("role")] string? Role,
        [property: JsonPropertyName("parts")] IReadOnlyList<GeminiPart>? Parts);

    private sealed record GeminiPart([property: JsonPropertyName("text")] string? Text);

    private sealed record GeminiGenerationConfig(
        [property: JsonPropertyName("maxOutputTokens")] int MaxOutputTokens,
        [property: JsonPropertyName("temperature")] double Temperature,
        [property: JsonPropertyName("responseMimeType")] string ResponseMimeType);

    private sealed record GeminiResponse(
        [property: JsonPropertyName("candidates")] IReadOnlyList<GeminiCandidate>? Candidates,
        [property: JsonPropertyName("usageMetadata")] GeminiUsage? UsageMetadata,
        [property: JsonPropertyName("promptFeedback")] GeminiPromptFeedback? PromptFeedback);

    private sealed record GeminiCandidate(
        [property: JsonPropertyName("content")] GeminiContent? Content,
        [property: JsonPropertyName("finishReason")] string? FinishReason);

    private sealed record GeminiPromptFeedback([property: JsonPropertyName("blockReason")] string? BlockReason);

    private sealed record GeminiUsage(
        [property: JsonPropertyName("promptTokenCount")] int PromptTokenCount,
        [property: JsonPropertyName("candidatesTokenCount")] int CandidatesTokenCount);
}
